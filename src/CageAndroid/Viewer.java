package cc.cageugc.remote;

import android.app.Activity;
import android.os.*;
import android.view.*;
import android.widget.*;
import android.text.InputType;
import android.content.SharedPreferences;
import org.webrtc.*;
import org.json.JSONObject;
import javax.net.ssl.HttpsURLConnection;
import java.net.URL;
import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;
import java.util.Collections;
import java.util.concurrent.atomic.AtomicBoolean;
import java.io.*;

public final class Viewer extends Activity {
    final Handler ui=new Handler(Looper.getMainLooper());
    final String[] modes={"pair","trusted","password","temp","manual"};
    final String[] grades={"auto","original","ultra","hd","smooth"};
    final String[] gradeNames={"自动","原画","超清","高清","流畅"};
    PeerConnectionFactory factory;
    EglBase egl;
    SurfaceViewRenderer canvas;
    volatile PeerConnection pc;
    DataChannel dc;
    LinearLayout root,form,bar;
    Button open,control;
    TextView state;
    EditText addr,code;
    Spinner desktop,mode,grade;
    SharedPreferences prefs;
    boolean owner=false;
    volatile int vw=0,vh=0;
    volatile int epoch;
    int dp(int i){return Math.round(i*getResources().getDisplayMetrics().density);}
    LinearLayout box(boolean vertical){
        LinearLayout l=new LinearLayout(this);l.setOrientation(vertical?1:0);l.setGravity(Gravity.CENTER_VERTICAL);return l;
    }
    TextView text(String value,int size){
        TextView t=new TextView(this);t.setText(value);t.setTextSize(size);t.setTextColor(0xff173653);t.setPadding(dp(8),dp(7),dp(8),dp(7));return t;
    }
    Button button(LinearLayout l,String title,Runnable action){
        Button b=new Button(this);b.setText(title);b.setAllCaps(false);b.setOnClickListener(v->action.run());l.addView(b);return b;
    }
    Spinner choice(LinearLayout l,String... items){
        Spinner s=new Spinner(this);s.setAdapter(new ArrayAdapter<String>(this,android.R.layout.simple_spinner_dropdown_item,items));l.addView(s);return s;
    }
    public void onCreate(Bundle data){
        super.onCreate(data);
        prefs=getSharedPreferences("hosts",MODE_PRIVATE);
        PeerConnectionFactory.initialize(PeerConnectionFactory.InitializationOptions.builder(this).createInitializationOptions());
        egl=EglBase.create();
        factory=PeerConnectionFactory.builder().setVideoDecoderFactory(new DefaultVideoDecoderFactory(egl.getEglBaseContext())).createPeerConnectionFactory();
        root=box(true);root.setBackgroundColor(0xfff3f7fc);setContentView(root);
        root.setOnApplyWindowInsetsListener((v,i)->{v.setPadding(i.getSystemWindowInsetLeft(),i.getSystemWindowInsetTop(),i.getSystemWindowInsetRight(),i.getSystemWindowInsetBottom());return i;});
        String build;
        try { build=getPackageManager().getPackageInfo(getPackageName(),0).versionName; }
        catch (android.content.pm.PackageManager.NameNotFoundException e) { build=""; }
        state=text("CageUGC  远程桌面 · "+build,15);root.addView(state);
        ScrollView scroll=new ScrollView(this);root.addView(scroll,new LinearLayout.LayoutParams(-1,0,1));
        form=box(true);form.setPadding(dp(18),dp(16),dp(18),dp(16));scroll.addView(form);
        form.addView(text("连接电脑",24));
        addr=new EditText(this);addr.setHint("https://主机地址:端口");addr.setText(prefs.getString("last","https://"));addr.setSingleLine();form.addView(addr);
        form.addView(text("录屏主机上的目标桌面",13));desktop=choice(form,"分身桌面","主桌面");
        form.addView(text("验证方式",13));mode=choice(form,"设备配对","已信任设备","固定密码","临时访问码","请求主机批准");
        code=new EditText(this);code.setInputType(InputType.TYPE_CLASS_TEXT|InputType.TYPE_TEXT_VARIATION_PASSWORD);code.setHint("访问码或密码");form.addView(code);
        open=button(form,"连接并观看",this::join);
        button(form,"清除配对记录",()->{prefs.edit().clear().apply();state.setText("已清除本机配对");});
        form.addView(text("使用受信任的 HTTPS 入口。点击或拖动画面操作，长按右键，双指滚动。",14));
        HorizontalScrollView strip=new HorizontalScrollView(this);bar=box(false);strip.addView(bar);root.addView(strip);strip.setVisibility(8);
        control=button(bar,"接管",()->send(owner?"release":"take",""));grade=choice(bar,gradeNames);
        grade.setOnItemSelectedListener(new AdapterView.OnItemSelectedListener(){
            public void onNothingSelected(AdapterView<?> v){}
            public void onItemSelected(AdapterView<?> v,View r,int i,long id){send("quality",",\"value\":\""+grades[i]+"\"");}
        });
        button(bar,"交还 AI",()->send("give",""));button(bar,"断开 / 切换",()->leave("连接已断开"));
        button(bar,"Esc",()->tap(27));button(bar,"回车",()->tap(13));button(bar,"空格",()->tap(32));
        button(bar,"输入",()->{EditText t=new EditText(this);new android.app.AlertDialog.Builder(this).setTitle("英文字母、数字和空格")
            .setView(t).setPositiveButton("发送",(d,i)->{for(char ch:t.getText().toString().toUpperCase(java.util.Locale.ROOT).toCharArray())if(ch==' '||ch>='A'&&ch<='Z'||ch>='0'&&ch<='9')tap(ch);}).show();});
        canvas=new SurfaceViewRenderer(this);
        canvas.init(egl.getEglBaseContext(),new RendererCommon.RendererEvents(){
            public void onFirstFrameRendered(){}
            public void onFrameResolutionChanged(int w,int h,int rot){vw=w;vh=h;}
        });
        canvas.setScalingType(RendererCommon.ScalingType.SCALE_ASPECT_FIT);
        root.addView(canvas,new LinearLayout.LayoutParams(-1,0,1));canvas.setVisibility(8);
        canvas.setOnTouchListener(this::touch);
    }
    void send(String type,String fields){
        if(dc!=null&&dc.state()==DataChannel.State.OPEN)dc.send(new DataChannel.Buffer(ByteBuffer.wrap(("{\"type\":\""+type+"\""+fields+"}").getBytes(StandardCharsets.UTF_8)),false));
    }
    void press(String type,int code,boolean down){if(owner)send(type,",\"code\":"+code+",\"down\":"+down);}
    void tap(int k){press("key",k,true);press("key",k,false);}
    boolean drag,valid;float x0,y0;
    Runnable hold=()->{if(valid&&!drag){valid=false;press("button",2,true);press("button",2,false);}};
    boolean touch(View v,MotionEvent e){
        if(!owner||vw==0||vh==0)return false;
        float z=Math.min(v.getWidth()/(float)vw,v.getHeight()/(float)vh);
        double x=(e.getX()-v.getWidth()/2f)/z/vw+0.5,y=(e.getY()-v.getHeight()/2f)/z/vh+0.5;
        int action=e.getActionMasked();
        if(action==0){x0=e.getX();y0=e.getY();valid=x>=0&&x<=1&&y>=0&&y<=1;if(valid)ui.postDelayed(hold,550);}
        if(action==MotionEvent.ACTION_POINTER_DOWN||action==MotionEvent.ACTION_CANCEL){
            valid=false;ui.removeCallbacks(hold);if(drag)press("button",0,false);drag=false;y0=e.getY();return true;
        }
        if(e.getPointerCount()>1){if(action==2)send("wheel",",\"delta\":"+Math.round((e.getY()-y0)*8));y0=e.getY();return true;}
        if(valid){
            if(action==2&&!drag&&Math.hypot(e.getX()-x0,e.getY()-y0)>dp(6)){ui.removeCallbacks(hold);press("button",0,true);drag=true;}
            send("move",",\"x\":"+x+",\"y\":"+y);
            if(action==1){ui.removeCallbacks(hold);if(!drag)press("button",0,true);press("button",0,false);drag=valid=false;}
        }
        return true;
    }
    final Runnable ping=new Runnable(){public void run(){if(pc!=null){send("ping","");ui.postDelayed(this,2500);}}};
    void join(){
        if(pc!=null)return;
        final int id=++epoch;
        open.setEnabled(false);state.setText("正在建立连接…");
        final String host=addr.getText().toString().trim().replaceAll("/+$","");
        final String auth=modes[mode.getSelectedItemPosition()];
        final String credential=auth.equals("trusted")?prefs.getString(host,""):code.getText().toString();
        final String desk=desktop.getSelectedItemPosition()==0?"clone":"main";
        final String quality=grades[grade.getSelectedItemPosition()];
        AtomicBoolean sent=new AtomicBoolean();
        Runnable post=()->{
            if(id!=epoch||pc==null||pc.getLocalDescription()==null||!sent.compareAndSet(false,true))return;
            final String offer=pc.getLocalDescription().description;
            new Thread(()->{
                try{
                    URL endpoint=new URL(host+"/connect");
                    if(!endpoint.getProtocol().equals("https")||endpoint.getUserInfo()!=null||!endpoint.getPath().equals("/connect"))throw new IOException();
                    HttpsURLConnection c=(HttpsURLConnection)endpoint.openConnection();
                    c.setInstanceFollowRedirects(false);c.setConnectTimeout(9000);c.setReadTimeout(50000);
                    c.setRequestProperty("Content-Type","application/json");c.setRequestProperty("X-Cage-Client","1");
                    c.setDoOutput(true);c.setRequestMethod("POST");
                    JSONObject body=new JSONObject().put("mode",auth).put("credential",credential).put("desktop",desk).put("device","Android").put("offer",offer).put("quality",quality);
                    try(OutputStream out=c.getOutputStream()){out.write(body.toString().getBytes(StandardCharsets.UTF_8));}
                    if(c.getResponseCode()!=200){fail(id,"连接被拒绝，请检查授权、目标桌面和主机状态");return;}
                    BufferedReader reader=new BufferedReader(new InputStreamReader(c.getInputStream(),StandardCharsets.UTF_8));
                    JSONObject a=new JSONObject(reader.readLine());reader.close();c.disconnect();
                    final String answer=a.getString("sdp");
                    ui.post(()->{
                        if(id!=epoch)return;
                        prefs.edit().putString("last",host).apply();code.setText("");
                        if(!a.optString("token").isEmpty()){prefs.edit().putString(host,a.optString("token")).apply();mode.setSelection(1);}
                        control.setEnabled(a.optBoolean("control"));
                        pc.setRemoteDescription(new Callback(id){public void onSetSuccess(){ui.post(()->{
                            if(id!=epoch)return;
                            formParent().setVisibility(8);barParent().setVisibility(0);canvas.setVisibility(0);
                            state.setText("仅观看 · "+(desk.equals("clone")?"分身桌面":"主桌面"));ping.run();
                        });}},new SessionDescription(SessionDescription.Type.ANSWER,answer));
                    });
                }catch(Exception ex){fail(id,"请检查 HTTPS 地址、证书和网络连接");}
            }).start();
        };
        PeerConnection.RTCConfiguration config=new PeerConnection.RTCConfiguration(Collections.emptyList());
        config.sdpSemantics=PeerConnection.SdpSemantics.UNIFIED_PLAN;
        pc=factory.createPeerConnection(config,new PeerConnection.Observer(){
            public void onTrack(RtpTransceiver tr){MediaStreamTrack track=tr.getReceiver().track();if(track instanceof VideoTrack)((VideoTrack)track).addSink(canvas);}
            public void onIceConnectionChange(PeerConnection.IceConnectionState s){if(s==PeerConnection.IceConnectionState.FAILED||s==PeerConnection.IceConnectionState.DISCONNECTED)fail(id,"媒体连接中断");}
            public void onIceGatheringChange(PeerConnection.IceGatheringState s){if(s==PeerConnection.IceGatheringState.COMPLETE)ui.post(post);}
            public void onSignalingChange(PeerConnection.SignalingState s){} public void onIceConnectionReceivingChange(boolean e){}
            public void onIceCandidate(IceCandidate c){} public void onIceCandidatesRemoved(IceCandidate[] c){}
            public void onAddStream(MediaStream s){} public void onRemoveStream(MediaStream s){}
            public void onDataChannel(DataChannel d){} public void onRenegotiationNeeded(){}
        });
        if(pc==null){leave("设备不支持 WebRTC");return;}
        RtpTransceiver.RtpTransceiverInit recv=new RtpTransceiver.RtpTransceiverInit(RtpTransceiver.RtpTransceiverDirection.RECV_ONLY);
        pc.addTransceiver(MediaStreamTrack.MediaType.MEDIA_TYPE_VIDEO,recv);pc.addTransceiver(MediaStreamTrack.MediaType.MEDIA_TYPE_AUDIO,recv);
        dc=pc.createDataChannel("control",new DataChannel.Init());
        dc.registerObserver(new DataChannel.Observer(){
            public void onBufferedAmountChange(long n){}public void onStateChange(){}
            public void onMessage(DataChannel.Buffer b){
                String x=StandardCharsets.UTF_8.decode(b.data).toString();
                ui.post(()->{if(id==epoch){owner=x.equals("control");control.setText(owner?"退回观看":"接管");state.setText(owner?"正在远程控制":x.equals("busy")?"操作忙，请重试":"仅观看");}});
            }
        });
        pc.createOffer(new Callback(id){public void onCreateSuccess(SessionDescription s){
            ui.post(()->{if(id==epoch)pc.setLocalDescription(new Callback(id){public void onSetSuccess(){ui.postDelayed(post,2500);}},s);});
        }},new MediaConstraints());
    }
    class Callback implements SdpObserver{
        int id; Callback(int i){id=i;}public void onSetSuccess(){} public void onCreateSuccess(SessionDescription s){}
        public void onSetFailure(String s){fail(id,"连接协商失败");}public void onCreateFailure(String s){fail(id,"无法建立媒体会话");}
    }
    void fail(int id,String msg){ui.post(()->{if(epoch==id)leave(msg);});}
    View formParent(){return (View)form.getParent();}View barParent(){return (View)bar.getParent();}
    void leave(String msg){
        ++epoch;ui.removeCallbacks(ping);ui.removeCallbacks(hold);
        if(dc!=null){send("release","");dc.unregisterObserver();dc.dispose();dc=null;}
        if(pc!=null){pc.close();pc.dispose();pc=null;}
        owner=drag=valid=false;open.setEnabled(true);control.setText("接管");
        canvas.clearImage();canvas.setVisibility(8);barParent().setVisibility(8);formParent().setVisibility(0);state.setText(msg);
    }
    public void onPause(){super.onPause();if(owner)send("release","");}
    public void onStop(){super.onStop();if(pc!=null)leave("已切到后台，连接已释放");}
    public void onDestroy(){leave("");canvas.release();factory.dispose();egl.release();super.onDestroy();}
}
