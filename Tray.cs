// SPDX-License-Identifier: LicenseRef-MITNC-1.0
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Windows.Forms;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

class Config {
    public string HomeId="", Target="", Title="未绑定对话", Mic="";
    public bool PreviewOnly=true;
    public int Key=6, Mods=0;
    public bool Paused=false;
}
class Choice { public string id {get;set;} public string label {get;set;} }
class Reply {
    public string kind,code,note,id,label,text;
    public Choice[] threads,mics;
}

partial class Tray : Form {
    [DllImport("user32.dll",SetLastError=true)] static extern bool RegisterHotKey(IntPtr hwnd,int id,uint flags,uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd,int id);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll",SetLastError=true)] static extern IntPtr SetWindowsHookEx(int n,Hook hook,IntPtr module,uint tid);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook,int n,IntPtr w,IntPtr l);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr window,int msg,IntPtr w,IntPtr l);
    delegate IntPtr Hook(int n,IntPtr w,IntPtr l);
    const int Press=0x8001, Release=0x8002;
    const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run",RunName="CodexVoicePTT";
    static readonly string Root=AppDomain.CurrentDomain.BaseDirectory;
    static readonly string ConfigFile=Path.Combine(Root,"settings.json");
    static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
    static readonly Encoding Utf=new UTF8Encoding(false);
    Config c;
    readonly NotifyIcon icon=new NotifyIcon();
    readonly Dictionary<string,Icon> icons=new Dictionary<string,Icon>();
    readonly ContextMenuStrip menu=new ContextMenuStrip();
    readonly System.Windows.Forms.Timer tick=new System.Windows.Forms.Timer{Interval=25};
    readonly Stopwatch held=new Stopwatch();
    Process worker;
    Hook hook;
    IntPtr hookId,window;
    bool keyboard, captured, recording, processing, ready, exiting, test, locked, editing;
    int failures=0, deliveries=0;
    DateTime retry=DateTime.MaxValue, refresh=DateTime.MinValue;
    string state="starting",info="正在加载",preview="";
    Choice[] threads=new Choice[0],mics=new Choice[0];

    static void Log(string text) {
        try {
            string file=Path.Combine(Root,"tray.log");
            if(File.Exists(file)&&new FileInfo(file).Length>100000) File.WriteAllText(file,"");
            File.AppendAllText(file,DateTime.Now.ToString("s")+" "+text+Environment.NewLine,Utf);
        }catch{}
    }
    [STAThread] public static void Main(){
        using(var gate=new Mutex(false,@"Local\CodexVoicePTT_145913")){
            try{
                try{if(!gate.WaitOne(0))return;}catch(AbandonedMutexException){}
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException+=delegate(object s,ThreadExceptionEventArgs e){Log("UI "+e.Exception.GetType().Name);};
                using(var tray=new Tray()){Application.Run();}
            }catch(Exception ex){Log("Main "+ex.GetType().Name);}
        }
    }
    protected override void SetVisibleCore(bool value){base.SetVisibleCore(false);}
    static Icon Glyph(Color color){
        using(var b=new Bitmap(64,64))
        using(var g=Graphics.FromImage(b))
        using(var brush=new SolidBrush(color))
        using(var pen=new Pen(Color.White,5)){
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);g.FillEllipse(brush,1,1,62,62);
            pen.StartCap=pen.EndCap=LineCap.Round;
            int[] h={5,12,19,10,5};
            for(int i=0;i<5;i++)g.DrawLine(pen,14+9*i,32-h[i],14+9*i,32+h[i]);
            IntPtr p=b.GetHicon();
            try{return (Icon)Icon.FromHandle(p).Clone();}finally{DestroyIcon(p);}
        }
    }
    public Tray(){
        ShowInTaskbar=false;window=Handle;
        c=File.Exists(ConfigFile) ? Json.Deserialize<Config>(File.ReadAllText(ConfigFile,Utf)) : new Config();
        if(c==null) c=new Config();
        if(String.IsNullOrWhiteSpace(c.Title)) c.Title="未绑定对话";
        test=c.PreviewOnly || String.IsNullOrWhiteSpace(c.Target);
        icons["ready"]=Glyph(Color.FromArgb(0,103,195));
        icons["record"]=Glyph(Color.Crimson);
        icons["work"]=Glyph(Color.FromArgb(110,60,216));
        icons["sent"]=Glyph(Color.FromArgb(0,144,93));
        icons["error"]=Glyph(Color.DarkOrange);
        icons["paused"]=Glyph(Color.SlateGray);
        icons["test"]=Glyph(Color.Teal);
        menu.ShowImageMargin=false;menu.ShowCheckMargin=true;
        menu.Font=new Font("Microsoft YaHei UI",10);
        menu.Items.Add("Codex 语音助手");
        menu.Opening+=delegate{BuildMenu();};
        icon.ContextMenuStrip=menu;
        icon.MouseClick+=delegate(object o,MouseEventArgs a){
            if(a.Button==MouseButtons.Left) menu.Show(Cursor.Position);
        };
        PaintStatus("starting","正在加载"); icon.Visible=true;
        SystemEvents.SessionSwitch+=OnSession;
        SystemEvents.PowerModeChanged+=OnPower;
        tick.Tick+=Tick;tick.Start();StartWorker();
    }
    void OnSession(object sender,SessionSwitchEventArgs e){
        bool leave=e.Reason==SessionSwitchReason.SessionLock || e.Reason==SessionSwitchReason.RemoteDisconnect || e.Reason==SessionSwitchReason.ConsoleDisconnect;
        bool enter=e.Reason==SessionSwitchReason.SessionUnlock || e.Reason==SessionSwitchReason.ConsoleConnect || e.Reason==SessionSwitchReason.RemoteConnect;
        if(leave||enter)Ui(delegate{locked=leave; if(leave)Finish(true); Rebind();});
    }
    void OnPower(object sender,PowerModeChangedEventArgs e){
        if(e.Mode==PowerModes.Suspend)Ui(delegate{locked=true;Finish(true);Rebind();});
        if(e.Mode==PowerModes.Resume)Ui(delegate{locked=false;Rebind();});
    }
    void Ui(Action a){
        if(exiting || IsDisposed)return;
        try{BeginInvoke(a);}catch(InvalidOperationException){}
    }
    static string Short(string s,int n){return s.Length<=n?s:s.Substring(0,n-1)+"…";}
    static string Label(int key,int mod){
        string k=key==6?"鼠标 5":key==5?"鼠标 4":key==4?"鼠标中键":(key>=48&&key<=57)?((char)key).ToString():((Keys)key).ToString();
        return ((mod&2)!=0?"Ctrl + ":"")+((mod&4)!=0?"Shift + ":"")+((mod&1)!=0?"Alt + ":"")+k;
    }
    void PaintStatus(string next,string text){
        state=next;info=text;
        string k=c.Paused?"paused":(next=="starting"||next=="pending")?"error":test&&next=="ready"?"test":next;
        icon.Icon=icons.ContainsKey(k)?icons[k]:icons["error"];
        icon.Text=Short("Codex 语音 · "+Label(c.Key,c.Mods)+"\n"+(c.Paused?"已暂停":test?"试音 · "+text:text)+" · "+Short(c.Title,12),63);
    }
    void Save(){
        try{
            string tmp=ConfigFile+".new";
            c.PreviewOnly=test;
            File.WriteAllText(tmp,Json.Serialize(c),Utf);
            if(File.Exists(ConfigFile)) File.Replace(tmp,ConfigFile,ConfigFile+".bak");
            else File.Move(tmp,ConfigFile);
        }catch(Exception ex){Log("Settings "+ex.GetType().Name);PaintStatus("error","设置未保存");}
    }
    void StartWorker(){
        retry=DateTime.MaxValue;
        try{
            Process p=new Process();
            p.StartInfo=new ProcessStartInfo(Path.Combine(Root,@"venv\Scripts\python.exe"),"-I -X utf8 -u voice.py"){
                WorkingDirectory=Root,UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,
                RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
                StandardOutputEncoding=Utf,StandardErrorEncoding=Utf};
            p.StartInfo.EnvironmentVariables["PYTHONUTF8"]="1";
            p.OutputDataReceived+=delegate(object o,DataReceivedEventArgs a){
                if(a.Data!=null)Ui(delegate{if(worker==p)HandleReply(a.Data);});
            };
            p.ErrorDataReceived+=delegate(object o,DataReceivedEventArgs a){
                if(a.Data!=null&&a.Data.Contains("Error:"))Log("worker runtime error");
            };
            p.EnableRaisingEvents=true;
            p.Exited+=delegate{Ui(delegate{if(worker==p)Failure();});};
            worker=p;p.Start();p.BeginOutputReadLine();p.BeginErrorReadLine();
            Log("worker started");
        }catch(Exception ex){Log("start "+ex.GetType().Name);Failure();}
    }
    void Failure(){
        ready=recording=processing=false;deliveries=0;
        Unbind();StopWorker();
        PaintStatus("error","识别服务已停止，请检查或重启");
        if(++failures<=3)retry=DateTime.UtcNow.AddSeconds(3);
    }
    void StopWorker(){
        var p=worker;worker=null;
        if(p==null)return;
        try{p.StandardInput.Close();if(!p.WaitForExit(1200))p.Kill();}catch{}
        p.Dispose();
    }
    void Command(object data){
        try{
            byte[] raw=Utf.GetBytes(Json.Serialize(data)+"\n");
            var w=worker.StandardInput.BaseStream;w.Write(raw,0,raw.Length);w.Flush();
        }catch{Failure();}
    }
    void HandleReply(string raw){
        Reply r;
        try{r=Json.Deserialize<Reply>(raw);}catch{return;}
        if(r==null)return;
        if(r.kind=="list"){
            threads=r.threads;mics=r.mics;
            if(!String.IsNullOrEmpty(r.note)&&!recording&&!processing)PaintStatus("error",r.note);
            return;
        }
        if(r.kind=="preview"){preview=r.text;return;}
        if(r.kind=="delivery"){
            deliveries=Math.Max(0,deliveries-1);
            if(!recording&&!processing){
                if(deliveries>0)PaintStatus("work","待投递 "+deliveries+" 条，可继续按键");
                else PaintStatus(r.code,r.note);
            }
            return;
        }
        if(r.kind=="bound"){
            if(String.IsNullOrEmpty(c.HomeId))c.HomeId=r.id;
            c.Target=r.id;c.Title=r.label;preview="";processing=false;
            PaintStatus("ready",test?"已绑定，取消试音后发送":"已绑定目标");Save();return;
        }
        if(r.kind!="status")return;
        if(r.code=="queued"){
            deliveries++;processing=false;
            PaintStatus("work",r.note);return;
        }
        if(!ready && r.code=="ready"){
            ready=true;failures=0;
            PaintStatus("ready",r.note);Rebind();RefreshList();return;
        }
        if(r.code!="work"&&r.code!="record"){
            processing=false;
            if(recording){recording=false;held.Stop();UnregisterHotKey(window,88);}
        }
        if(r.code!="record"||recording)PaintStatus(r.code,r.note);
    }
    void RefreshList(){
        refresh=DateTime.UtcNow.AddSeconds(60);
        Command(new { @do="list" });
    }
    static bool Down(int key){return (GetAsyncKeyState(key)&0x8000)!=0;}
    static int Mods(){return (Down(17)?2:0)|(Down(16)?4:0)|(Down(18)?1:0);}
    bool Bind(){
        if(!ready||c.Paused||locked||editing)return true;
        if(c.Key==5||c.Key==6||c.Key==4){
            hook=Mouse;
            hookId=SetWindowsHookEx(14,hook,GetModuleHandle(null),0);
            return hookId!=IntPtr.Zero;
        }
        keyboard=RegisterHotKey(window,77,(uint)(c.Mods|0x4000),(uint)c.Key);
        return keyboard;
    }
    void Unbind(){
        if(hookId!=IntPtr.Zero){UnhookWindowsHookEx(hookId);hookId=IntPtr.Zero;}
        if(keyboard)UnregisterHotKey(window,77);
        keyboard=captured=false;
    }
    void Rebind(){
        Unbind();
        if(!Bind())PaintStatus("error","按键冲突，请改键");
    }
    void Change(int key,int mods){
        if(recording||processing)return;
        Unbind();
        int old=c.Key,om=c.Mods;c.Key=key;c.Mods=mods;
        if(!Bind()){
            c.Key=old;c.Mods=om;Bind();
            PaintStatus("error","快捷键冲突，已保留原设置");return;
        }
        PaintStatus("ready","按键已更新");Save();
    }
    IntPtr Mouse(int n,IntPtr w,IntPtr l){
        // 只处理绑定的鼠标按钮。钩子里不做录音、识别、日志和界面操作。
        int m=(int)w;
        if(n>=0 && (m==0x20b||m==0x20c||m==0x207||m==0x208)){
            int key=(m==0x207||m==0x208)?4:4+((Marshal.ReadInt32(l,8)>>16)&65535);
            if(key==c.Key){
                bool down=m==0x20b||m==0x207;
                if(down && (captured || (c.Mods==0||Mods()==c.Mods))){
                    if(!captured){captured=true;PostMessage(window,Press,IntPtr.Zero,IntPtr.Zero);}
                    return (IntPtr)1;
                }
                if(!down && captured){
                    captured=false;PostMessage(window,Release,IntPtr.Zero,IntPtr.Zero);
                    return (IntPtr)1;
                }
            }
        }
        return CallNextHookEx(hookId,n,w,l);
    }
    protected override void WndProc(ref Message m){
        if(m.Msg==Press||m.Msg==Release){
            if(m.Msg==Press)BeginCapture();else Finish(false);
            return;
        }
        if(m.Msg==0x312){
            if(m.WParam==(IntPtr)77)BeginCapture();
            if(m.WParam==(IntPtr)88)Finish(true);
            return;
        }
        if(m.Msg==0x11 && recording)Finish(true);
        base.WndProc(ref m);
    }
    void BeginCapture(){
        if(!ready||c.Paused||exiting||locked||recording||processing||editing||menu.Visible)return;
        preview="";recording=true;held.Restart();
        RegisterHotKey(window,88,0x4000,27);
        PaintStatus("record","正在打开麦克风");
        Command(new { @do="record", target=c.Target, mic=c.Mic, test=test||String.IsNullOrWhiteSpace(c.Target) });
    }
    void Finish(bool cancel){
        if(!recording)return;
        held.Stop();recording=false;processing=true;UnregisterHotKey(window,88);
        cancel|=held.ElapsedMilliseconds<450||held.ElapsedMilliseconds>=60000||locked||Down(27);
        PaintStatus("work",cancel?"正在取消":"正在识别");
        Command(new { @do=cancel?"cancel":"send" });
    }
    void Tick(object sender,EventArgs e){
        if(recording){
            if(held.ElapsedMilliseconds>=60000||Down(27))Finish(true);
            else if(keyboard && (!Down(c.Key)||(Mods()&c.Mods)!=c.Mods))Finish(false);
        }
        if(!ready && DateTime.UtcNow>=retry)StartWorker();
        if(ready&&!recording&&!processing&&DateTime.UtcNow>=refresh)RefreshList();
    }
    static ToolStripMenuItem Item(ToolStripItemCollection parent,string label,Action action,bool check=false,bool enabled=true){
        var t=new ToolStripMenuItem(label.Replace("&","&&")){Checked=check,Enabled=enabled};
        if(action!=null)t.Click+=delegate{action();};
        parent.Add(t);return t;
    }
    static void ClearItems(ToolStripItemCollection items){
        while(items.Count>0){var i=items[0];items.RemoveAt(0);i.Dispose();}
    }
    void BindTarget(string id){
        if(recording||processing||!ready)return;
        processing=true;Command(new { @do="bind",target=id });
    }
    void FromClipboard(){
        try{
            string text=Clipboard.GetText().Trim();
            var m=Regex.Match(text,@"^(?:codex://(?:threads?|local|conversations?)/)?([0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12})(?:[?#].*)?$",RegexOptions.IgnoreCase);
            if(m.Success){BindTarget(m.Groups[1].Value);return;}
        }catch{}
        PaintStatus("error","请复制 Codex 对话链接或完整 ID");
    }
    public static bool Auto(){
        using(var key=Registry.CurrentUser.OpenSubKey(RunKey)){
            return key!=null&&(string)key.GetValue(RunName,"")=="\""+Application.ExecutablePath+"\"";
        }
    }
    public static void Auto(bool enable){
        using(var key=Registry.CurrentUser.CreateSubKey(RunKey)){
            if(enable)key.SetValue(RunName,"\""+Application.ExecutablePath+"\"");
            else if(Auto())key.DeleteValue(RunName,false);
        }
    }
    void BuildMenu(){
        var a=menu.Items;ClearItems(a);
        bool idle=ready&&!processing&&!recording;
        Item(a,"Codex 语音  ·  "+Label(c.Key,c.Mods),null,false,false);
        Item(a,(c.Paused?"已暂停":info)+"  /  "+Short(c.Title,18),null,false,false);
        if(test&&preview.Length>0)Item(a,"试音  ·  "+Short(preview,38),null,false,false);
        a.Add(new ToolStripSeparator());
        Item(a,c.Paused?"恢复使用":"暂停并释放按键",delegate{
            if(recording)Finish(true);c.Paused=!c.Paused;PaintStatus("ready","就绪");Rebind();Save();
        },false,ready&&!processing);
        bool bound=!String.IsNullOrWhiteSpace(c.Target);
        Item(a,bound?"仅试音，不发送":"仅试音，请先在「发送到」选择对话",delegate{
            test=!test;preview="";PaintStatus("ready",test?"试音已开启":"就绪");Save();},test,idle&&bound);
        var dest=Item(a,"发送到  ·  "+Short(c.Title,15),null,false,idle).DropDownItems;
        if(!String.IsNullOrEmpty(c.HomeId))
            Item(dest,"首次绑定的对话  ·  "+c.HomeId.Substring(Math.Max(0,c.HomeId.Length-5)),delegate{BindTarget(c.HomeId);},c.Target==c.HomeId);
        Item(dest,"绑定已复制的对话链接或 ID",FromClipboard);
        Item(dest,"刷新最近对话列表",RefreshList);
        dest.Add(new ToolStripSeparator());
        foreach(var row in threads){
            Choice t=row;if(t.id==c.HomeId)continue;
            Item(dest,Short(t.label,24)+"  ·  "+t.id.Substring(t.id.Length-5),delegate{BindTarget(t.id);},c.Target==t.id);
        }
        var keys=Item(a,"更改按键  ·  "+Label(c.Key,c.Mods),null,false,idle).DropDownItems;
        foreach(int code in new[]{6,5,4,205,206,120,121,386}){
            int key=code%100,mod=code/100;
            if(code==120||code==121){key=code;mod=0;}
            Item(keys,Label(key,mod)+(code==6?"（默认）":""),delegate{Change(key,mod);},c.Key==key&&c.Mods==mod);
        }
        keys.Add(new ToolStripSeparator());
        Item(keys,"自定义按键…",delegate{Ui(CustomKey);});
        var mic=Item(a,"麦克风",null,false,idle).DropDownItems;
        Item(mic,"跟随 Windows 默认输入",delegate{c.Mic="";Save();},c.Mic=="");
        foreach(var entry in mics){
            Choice d=entry;Item(mic,d.label,delegate{c.Mic=d.id;Save();},c.Mic==d.id);
        }
        Item(a,"登录 Windows 后自动启动",delegate{Auto(!Auto());},Auto());
        a.Add(new ToolStripSeparator());
        Item(a,"打开使用说明书",delegate{Process.Start(new ProcessStartInfo(Path.Combine(Root,"使用说明书.html")){UseShellExecute=true});});
        Item(a,"重启识别服务",delegate{
            ready=false;Unbind();StopWorker();failures=0;PaintStatus("starting","正在重启");StartWorker();
        },false,!recording&&!processing&&deliveries==0);
        Item(a,deliveries==0?"退出并释放按键":"投递完成后可退出",Quit,false,deliveries==0&&!processing);
    }
    void CustomKey(){
        if(editing||recording||processing||!ready)return;
        editing=true;Unbind();
        int k=c.Key,mod=c.Mods;bool ok=false;
        try{
            using(var f=new Form()){
                f.Text="Codex 语音助手 · 自定义按键";f.StartPosition=FormStartPosition.CenterScreen;
                f.FormBorderStyle=FormBorderStyle.FixedDialog;f.MinimizeBox=f.MaximizeBox=false;
                f.ClientSize=new Size(420,224);f.BackColor=Color.White;
                f.Font=new Font("Microsoft YaHei UI",10);
                f.AutoScaleMode=AutoScaleMode.Dpi;
                f.Controls.Add(new Label{Text="勾选组合键，再从列表中选择要按住的主键",AutoSize=true,Location=new Point(20,18)});
                var boxes=new List<CheckBox>();
                for(int i=0;i<3;i++){
                    CheckBox b=new CheckBox{Text=new[]{"Alt","Ctrl","Shift"}[i],Checked=(mod&(1<<i))!=0,
                        Location=new Point(22+i*110,52),AutoSize=true};
                    f.Controls.Add(b);boxes.Add(b);
                }
                var combo=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Location=new Point(20,85),Width=375,MaxDropDownItems=12};
                var codes=new List<int>{6,5,4};
                codes.AddRange(Enumerable.Range(112,24));codes.AddRange(Enumerable.Range(65,26));codes.AddRange(Enumerable.Range(48,10));
                codes.AddRange(Enumerable.Range(96,10));codes.AddRange(new[]{32,45,36,35,33,34,145,19,106,107,109,111});
                foreach(int key in codes)combo.Items.Add(Label(key,0));
                combo.SelectedIndex=Math.Max(0,codes.IndexOf(k));f.Controls.Add(combo);
                var tip=new Label{Text="字母、数字和空格需配合 Ctrl 或 Alt 使用。",Location=new Point(20,125),Size=new Size(380,28),ForeColor=Color.DimGray};
                f.Controls.Add(tip);
                var save=new Button{Text="保存",Location=new Point(202,170),Size=new Size(92,34)};
                var cancel=new Button{Text="取消",DialogResult=DialogResult.Cancel,Location=new Point(303,170),Size=new Size(92,34)};
                save.Click+=delegate{
                    k=codes[combo.SelectedIndex];mod=0;
                    for(int i=0;i<3;i++)if(boxes[i].Checked)mod|=1<<i;
                    if((k==32||(k>=48&&k<=90))&&(mod&3)==0){tip.ForeColor=Color.Firebrick;return;}
                    if(k>6){
                        if(!RegisterHotKey(window,89,(uint)(mod|0x4000),(uint)k)){
                            tip.Text="这个快捷键已被占用，请换一个。";tip.ForeColor=Color.Firebrick;return;
                        }
                        UnregisterHotKey(window,89);
                    }
                    ok=true;f.Close();
                };
                f.Controls.Add(save);f.Controls.Add(cancel);f.AcceptButton=save;f.CancelButton=cancel;f.ShowDialog();
            }
        }finally{editing=false;if(ok)Change(k,mod);else Rebind();}
    }
    void Quit(){
        if(exiting)return;
        exiting=true;tick.Stop();
        SystemEvents.SessionSwitch-=OnSession;SystemEvents.PowerModeChanged-=OnPower;
        Unbind();UnregisterHotKey(window,88);
        icon.Visible=false;icon.Dispose();StopWorker();
        foreach(var i in icons.Values)i.Dispose();
        Log("stopped");Application.ExitThread();
    }
}
