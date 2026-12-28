// SPDX-License-Identifier: LicenseRef-MITNC-1.0
// Copyright (c) 2026 Evefliver
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <Windows.h>
#include <d3d11.h>
#include <dwmapi.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
#include <chrono>
#include <cstddef>
#include <cstring>
#include <thread>
#include <mutex>
#include <memory>

using namespace winrt;
using namespace winrt::Windows::Graphics;
using namespace winrt::Windows::Graphics::Capture;
using namespace winrt::Windows::Graphics::DirectX;
using namespace winrt::Windows::Graphics::DirectX::Direct3D11;

static RECT FrameBounds(HWND window, SizeInt32 size)
{
    const auto sameSize = [size](RECT bounds) {
        return bounds.right - bounds.left == size.Width && bounds.bottom - bounds.top == size.Height;
    };
    RECT bounds{};
    if (SUCCEEDED(DwmGetWindowAttribute(window, DWMWA_EXTENDED_FRAME_BOUNDS, &bounds, sizeof(bounds))) && sameSize(bounds))
        return bounds;
    if (GetWindowRect(window, &bounds) && sameSize(bounds))
        return bounds;
    throw_hresult(HRESULT_FROM_WIN32(ERROR_INVALID_DATA));
}

// Serialize the immediate context. Still shots close their session on return.
// A bounded live request owns its pool until the worker releases that request.
struct CaptureResources
{
    com_ptr<ID3D11Device> device;
    com_ptr<ID3D11DeviceContext> context;
    com_ptr<ID3D11Texture2D> staging;
    IDirect3DDevice captureDevice{ nullptr };

    CaptureResources()
    {
        check_hresult(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
            nullptr, 0, D3D11_SDK_VERSION, device.put(), nullptr, context.put()));
        com_ptr<::IInspectable> inspectable;
        check_hresult(CreateDirect3D11DeviceFromDXGIDevice(device.as<IDXGIDevice>().get(), inspectable.put()));
        captureDevice = inspectable.as<IDirect3DDevice>();
    }
};

static std::mutex captureLock;
static std::unique_ptr<CaptureResources> cache;

static void Readback(const Direct3D11CaptureFrame& frame,HWND window,int x,int y,int width,int height,void* pixels,int stride)
{
    auto& context=cache->context;
    auto& staging=cache->staging;
    const auto bounds = FrameBounds(window, frame.ContentSize());
    if (x < bounds.left || y < bounds.top || x + width > bounds.right || y + height > bounds.bottom)
        throw_hresult(E_INVALIDARG);
    com_ptr<ID3D11Texture2D> texture;
    const auto surface = frame.Surface().as<::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess>();
    check_hresult(surface->GetInterface(__uuidof(ID3D11Texture2D), texture.put_void()));
    D3D11_TEXTURE2D_DESC description{};
    texture->GetDesc(&description);
    if (x - bounds.left + width > static_cast<int>(description.Width) ||
        y - bounds.top + height > static_cast<int>(description.Height))
        throw_hresult(E_INVALIDARG);
    description.Width = width;
    description.Height = height;
    description.Usage = D3D11_USAGE_STAGING;
    description.BindFlags = 0;
    description.MiscFlags = 0;
    description.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    D3D11_TEXTURE2D_DESC previous{};
    if (staging) staging->GetDesc(&previous);
    if (previous.Width != description.Width || previous.Height != description.Height || previous.Format != description.Format)
    {
        staging = nullptr;
        check_hresult(cache->device->CreateTexture2D(&description, nullptr, staging.put()));
    }
    const auto left = static_cast<UINT>(x - bounds.left);
    const auto top = static_cast<UINT>(y - bounds.top);
    const D3D11_BOX region{ left, top, 0, left + width, top + height, 1 };
    context->CopySubresourceRegion(staging.get(), 0, 0, 0, 0, texture.get(), 0, &region);
    D3D11_MAPPED_SUBRESOURCE mapped{};
    check_hresult(context->Map(staging.get(), 0, D3D11_MAP_READ, 0, &mapped));
    for (int row = 0; row < height; ++row)
        std::memcpy(static_cast<std::byte*>(pixels) + row * stride,
            static_cast<const std::byte*>(mapped.pData) + row * mapped.RowPitch, width * 4);
    context->Unmap(staging.get(), 0);
}

struct LiveWindow
{
    HWND target;
    GraphicsCaptureItem item{nullptr};
    Direct3D11CaptureFramePool pool{nullptr};
    GraphicsCaptureSession session{nullptr};
    SizeInt32 size{};
    int64_t latest=0;
    explicit LiveWindow(HWND window):target(window)
    {
        if(!GraphicsCaptureSession::IsSupported())throw_hresult(E_NOTIMPL);
        auto interop=get_activation_factory<GraphicsCaptureItem,IGraphicsCaptureItemInterop>();
        check_hresult(interop->CreateForWindow(window,guid_of<IGraphicsCaptureItem>(),put_abi(item)));
        size=item.Size();
        if(size.Width<1||size.Height<1)throw_hresult(E_INVALIDARG);
        if(!cache)cache=std::make_unique<CaptureResources>();
        pool=Direct3D11CaptureFramePool::CreateFreeThreaded(cache->captureDevice,
            DirectXPixelFormat::B8G8R8A8UIntNormalized,2,size);
        session=pool.CreateCaptureSession(item);
        session.IsCursorCaptureEnabled(false);
        session.StartCapture();
    }
    ~LiveWindow()
    {
        try{if(session)session.Close();}catch(...){}
        try{if(pool)pool.Close();}catch(...){}
    }
    bool Read(int x,int y,int w,int h,void* output,int stride,int wait,int64_t minimum,int64_t& stamp)
    {
        auto deadline=std::chrono::steady_clock::now()+std::chrono::milliseconds(wait);
        do
        {
            auto next=pool.TryGetNextFrame();
            if(next)
            {
                // Skip queued frames already superseded while the reader was busy.
                for(int i=0;i<2;i++)
                {
                    auto newer=pool.TryGetNextFrame();
                    if(!newer)break;
                    next.Close();
                    next=std::move(newer);
                }
                const auto actual=next.ContentSize();
                if(actual.Width!=size.Width || actual.Height!=size.Height)
                    throw_hresult(HRESULT_FROM_WIN32(ERROR_INVALID_DATA));
                stamp=next.SystemRelativeTime().count();
                if(stamp>latest && stamp>=minimum)
                {
                    Readback(next,target,x,y,w,h,output,stride);
                    latest=stamp;
                    next.Close();
                    return true;
                }
                next.Close();
            }
            std::this_thread::sleep_for(std::chrono::milliseconds(1));
        }while(std::chrono::steady_clock::now()<deadline);
        return false;
    }
};
static std::unique_ptr<LiveWindow> liveWindow;

extern "C" __declspec(dllexport) HRESULT CaptureLiveWindow(HWND hwnd,int x,int y,int width,int height,
    void* pixels,int stride,int milliseconds,int64_t minimum,int64_t* stamp) noexcept
{
    if(!hwnd || !pixels || !stamp || width<1 || height<1 || width>32768 || height>32768 ||
        stride<4*width || milliseconds<1 || milliseconds>350)return E_INVALIDARG;
    const HRESULT apartment=CoInitializeEx(nullptr,COINIT_MULTITHREADED);
    if(FAILED(apartment))return apartment;
    HRESULT result=S_OK;
    {
        const std::lock_guard<std::mutex> guard(captureLock);
        try
        {
            if(!liveWindow || liveWindow->target!=hwnd)
            {
                liveWindow.reset();
                liveWindow=std::make_unique<LiveWindow>(hwnd);
            }
            if(!liveWindow->Read(x,y,width,height,pixels,stride,milliseconds,minimum,*stamp))result=S_FALSE;
        }
        catch(const hresult_error& error){result=error.code();}
        catch(...){result=E_FAIL;}
        if(FAILED(result)){liveWindow.reset();cache.reset();}
    }
    CoUninitialize();
    return result;
}

extern "C" __declspec(dllexport) void CloseLiveWindow() noexcept
{
    const HRESULT apartment=CoInitializeEx(nullptr,COINIT_MULTITHREADED);
    if(FAILED(apartment))return;
    {
        const std::lock_guard<std::mutex> guard(captureLock);
        liveWindow.reset();
    }
    CoUninitialize();
}

static void CopyWindowFrame(HWND window, int x, int y, int width, int height, void* pixels, int stride)
{
    if (!GraphicsCaptureSession::IsSupported())
        throw_hresult(E_NOTIMPL);
    const auto interop = get_activation_factory<GraphicsCaptureItem, IGraphicsCaptureItemInterop>();
    GraphicsCaptureItem item{ nullptr };
    check_hresult(interop->CreateForWindow(window, guid_of<IGraphicsCaptureItem>(), put_abi(item)));
    if (item.Size().Width <= 0 || item.Size().Height <= 0)
        throw_hresult(E_INVALIDARG);

    if (!cache) cache = std::make_unique<CaptureResources>();
    // On a Windows child desktop, opening a new session on a pool whose
    // session was closed can fail with E_UNEXPECTED. Bind the pool lifetime
    // to that session, retaining the expensive device and readback texture.
    const auto pool = Direct3D11CaptureFramePool::CreateFreeThreaded(cache->captureDevice,
        DirectXPixelFormat::B8G8R8A8UIntNormalized, 2, item.Size());
    const auto session = pool.CreateCaptureSession(item);
    session.IsCursorCaptureEnabled(false);
    session.StartCapture();
    const auto deadline = std::chrono::steady_clock::now() + std::chrono::milliseconds(600);
    Direct3D11CaptureFrame frame{ nullptr };
    do
    {
        frame = pool.TryGetNextFrame();
        if (frame) break;
        std::this_thread::sleep_for(std::chrono::milliseconds(3));
    } while (std::chrono::steady_clock::now() < deadline);
    if (!frame)
        throw_hresult(HRESULT_FROM_WIN32(ERROR_TIMEOUT));

    Readback(frame,window,x,y,width,height,pixels,stride);
    frame.Close();
    session.Close();
    pool.Close();
}

extern "C" __declspec(dllexport) HRESULT CaptureEditorWindow(HWND window, int x, int y, int width, int height,
    void* pixels, int stride) noexcept
{
    if (!window || !pixels || width <= 0 || height <= 0 || width > 32768 || height > 32768 || stride < width * 4)
        return E_INVALIDARG;
    const HRESULT apartment = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    if (FAILED(apartment)) return apartment;
    const std::lock_guard<std::mutex> guard(captureLock);
    HRESULT result = S_OK;
    try { CopyWindowFrame(window, x, y, width, height, pixels, stride); }
    catch (const hresult_error& error) { result = error.code(); }
    catch (...) { result = E_FAIL; }
    if (FAILED(result) && !liveWindow) cache.reset();
    CoUninitialize();
    return result;
}

extern "C" __declspec(dllexport) void ReleaseCaptureResources() noexcept
{
    const HRESULT apartment = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    if (FAILED(apartment)) return;
    {
        const std::lock_guard<std::mutex> guard(captureLock);
        if(!liveWindow)cache.reset();
    }
    CoUninitialize();
}
