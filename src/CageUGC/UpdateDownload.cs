using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;

namespace CageUGC;

// Retry only idempotent fetches. A resume has to start at the exact byte
// requested. The caller always checks the completed file's trusted digest.
internal static class UpdateDownload
{
    private static bool Transient(Exception e,CancellationToken stop) => !stop.IsCancellationRequested && e switch
    {
        OperationCanceledException=>true,
        HttpRequestException h=>h.StatusCode is null or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests ||
            (int)h.StatusCode>=500,
        _=>false
    };
    private static HttpRequestMessage Request(Uri url)
    {
        var request=new HttpRequestMessage(HttpMethod.Get,url);
        request.Headers.UserAgent.ParseAdd("CageUGC-Updater/1.2");
        return request;
    }
    internal static async Task<byte[]> Small(HttpClient http,Uri url,int max,CancellationToken stop,bool missingIsEmpty=false)
    {
        for(int attempt=0;;attempt++)
        {
            stop.ThrowIfCancellationRequested();
            try
            {
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(TimeSpan.FromSeconds(14));
                using var request=Request(url);
                using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token).ConfigureAwait(false);
                if(missingIsEmpty && response.StatusCode==HttpStatusCode.NotFound)return [];
                response.EnsureSuccessStatusCode();
                if(response.Content.Headers.ContentLength>max)throw new InvalidDataException("上游版本信息超出限制。");
                await response.Content.LoadIntoBufferAsync(max,timeout.Token).ConfigureAwait(false);
                return await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
            }
            catch(Exception e) when(attempt<2&&Transient(e,stop))
            {
                await Task.Delay(350*(attempt+1),stop).ConfigureAwait(false);
            }
        }
    }
    internal static async Task FileTo(HttpClient client,Uri url,string file,long max,string title,
        IProgress<UpdateStep>? progress,CancellationToken stop)
    {
        using var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None,128*1024,true);
        byte[] buffer=new byte[128*1024];
        long? length=null;
        EntityTagHeaderValue? tag=null;
        var clock=Stopwatch.StartNew();
        for(int attempt=0;;attempt++)
        {
            stop.ThrowIfCancellationRequested();
            try
            {
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(stop);
                limit.CancelAfter(TimeSpan.FromSeconds(35));
                using var request=Request(url);
                if(output.Position>0)
                {
                    request.Headers.Range=new RangeHeaderValue(output.Position,null);
                    if(tag is {IsWeak:false})request.Headers.IfRange=new RangeConditionHeaderValue(tag);
                }
                using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,limit.Token).ConfigureAwait(false);
                if(response.StatusCode==HttpStatusCode.RequestedRangeNotSatisfiable&&output.Position>0)
                {
                    output.SetLength(0);output.Position=0;length=null;tag=null;
                    throw new HttpRequestException("下载起点已过期。");
                }
                response.EnsureSuccessStatusCode();
                var headers=response.Content.Headers;
                if(response.StatusCode==HttpStatusCode.PartialContent)
                {
                    var range=headers.ContentRange;
                    if(range==null||range.Unit!="bytes"||range.From!=output.Position||
                        range.Length is not >0||length!=null&&length!=range.Length||
                        tag!=null&&response.Headers.ETag!=null&&!tag.Equals(response.Headers.ETag))
                    {
                        output.SetLength(0);output.Position=0;length=null;tag=null;
                        throw new HttpRequestException("下载范围或版本已变化。");
                    }
                    length=range.Length;
                }
                else
                {
                    output.SetLength(0);output.Position=0;
                    length=headers.ContentLength;
                }
                tag=response.Headers.ETag;
                if(length>max)throw new InvalidDataException("下载文件超过大小限制。");
                if(length is >0&&Path.GetPathRoot(file) is string root&&root.Length>0)
                {
                    var drive=new DriveInfo(root);
                    if(drive.IsReady&&drive.AvailableFreeSpace<length-output.Position+8*1024*1024)
                        throw new IOException("磁盘空间不足，请释放空间后再下载。");
                }
                progress?.Report(new(title,output.Position,length,Bytes:true));
                using var body=await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
                while(true)
                {
                    limit.CancelAfter(TimeSpan.FromSeconds(35));
                    int n;
                    try { n=await body.ReadAsync(buffer,limit.Token).ConfigureAwait(false); }
                    catch(IOException e){throw new HttpRequestException("读取更新数据时断开。",e);}
                    if(n==0)break;
                    if(output.Position+n>max||length!=null&&output.Position+n>length)
                        throw new InvalidDataException("下载文件与声明大小不符。");
                    await output.WriteAsync(buffer.AsMemory(0,n),stop).ConfigureAwait(false);
                    if(clock.ElapsedMilliseconds>=95)
                    {
                        progress?.Report(new(title,output.Position,length,Bytes:true));
                        clock.Restart();
                    }
                }
                if(output.Position==0||length!=null&&output.Position!=length)
                    throw new HttpRequestException("文件尚未传输完整。");
                await output.FlushAsync(stop).ConfigureAwait(false);
                progress?.Report(new(title,output.Position,length??output.Position,Bytes:true));
                return;
            }
            catch(Exception e) when(attempt<2&&Transient(e,stop))
            {
                progress?.Report(new($"{title} · 正在重试 {attempt+1}/2",output.Position,length,Bytes:true));
                await Task.Delay(400*(attempt+1),stop).ConfigureAwait(false);
            }
        }
    }
}
