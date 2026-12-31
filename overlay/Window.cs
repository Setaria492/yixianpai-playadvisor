using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Yx.Shared;
using YxDraw;
using Obj=System.Collections.Generic.Dictionary<string,object>;
namespace System.Runtime.CompilerServices { internal static class IsExternalInit {} }
namespace DamageProbe {
class Tool : Form {
    protected override bool ShowWithoutActivation=>true;
    protected override CreateParams CreateParams {
        get {var p=base.CreateParams;p.ExStyle|=0x80;return p;}
    }
    public Tool(){
        FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=false;
        TopMost=true;AutoScaleMode=AutoScaleMode.None;BackColor=Color.FromArgb(20,17,15);
        StartPosition=FormStartPosition.Manual;
    }
}
class JadeTab : Control {
    static FontFamily Pick(params string[] names){
        var all=FontFamily.Families;
        foreach(var name in names){
            var family=all.FirstOrDefault(f=>string.Equals(f.Name.Trim(),name,StringComparison.OrdinalIgnoreCase));
            if(family!=null)return family;
        }
        return FontFamily.GenericSerif;
    }
    static readonly FontFamily MainFamily=Pick("华文行楷","STXingkai","楷体","KaiTi","华文楷体","STKaiti");
    public JadeTab(){
        SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|
            ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
        BackColor=Color.FromArgb(11,33,26);
        Cursor=Cursors.Hand;
    }
    // Design coordinates are the original 220x500 slip. Everything is drawn
    // directly by GDI+; the tab uses no bitmap, SVG, or cloud ornament.
    public static GraphicsPath SlipPath(float left,float top,float right,float bottom,
        float curveStartX,float topCurveEnd,float bottomCurveStart){
        var path=new GraphicsPath();
        path.StartFigure();
        path.AddLine(left,top,curveStartX,top);
        path.AddBezier(curveStartX,top,curveStartX+(right-curveStartX)*2/3,top,
            right,topCurveEnd+(top-topCurveEnd)*2/3,right,topCurveEnd);
        path.AddLine(right,topCurveEnd,right,bottomCurveStart);
        path.AddBezier(right,bottomCurveStart,right,bottomCurveStart+(bottom-bottomCurveStart)*2/3,
            curveStartX+(right-curveStartX)*2/3,bottom,curveStartX,bottom);
        path.AddLine(curveStartX,bottom,left,bottom);
        path.CloseFigure();
        return path;
    }
    public static GraphicsPath Outline(){
        return SlipPath(4,5,185,495,143,46,454);
    }
    static LinearGradientBrush JadeBrush(){
        var b=new LinearGradientBrush(new PointF(4,5),new PointF(185,495),
            Color.FromArgb(0x38,0x66,0x4F),Color.FromArgb(0x0B,0x21,0x1A));
        b.InterpolationColors=new ColorBlend{
            Colors=new[]{Color.FromArgb(0x38,0x66,0x4F),Color.FromArgb(0x19,0x40,0x32),Color.FromArgb(0x0B,0x21,0x1A)},
            Positions=new[]{0f,0.48f,1f}
        };
        return b;
    }
    static LinearGradientBrush GoldBrush(){
        var b=new LinearGradientBrush(new PointF(4,5),new PointF(185,495),
            Color.FromArgb(0xF2,0xDD,0xA7),Color.FromArgb(0xE8,0xC7,0x7C));
        b.InterpolationColors=new ColorBlend{
            Colors=new[]{Color.FromArgb(0xF2,0xDD,0xA7),Color.FromArgb(0xB2,0x8A,0x48),Color.FromArgb(0xE8,0xC7,0x7C)},
            Positions=new[]{0f,0.5f,1f}
        };
        return b;
    }
    static GraphicsPath RoundRect(float x,float y,float w,float h,float r){
        var p=new GraphicsPath();
        p.AddArc(x,y,r*2,r*2,180,90);
        p.AddArc(x+w-r*2,y,r*2,r*2,270,90);
        p.AddArc(x+w-r*2,y+h-r*2,r*2,r*2,0,90);
        p.AddArc(x,y+h-r*2,r*2,r*2,90,90);
        p.CloseFigure();
        return p;
    }
    static void DrawCentered(Graphics g,string text,FontFamily family,float size,
        RectangleF rect,Color fill,Color outline,float outlineWidth){
        using(var path=new GraphicsPath())
        using(var format=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center}){
            path.AddString(text,family,(int)FontStyle.Regular,size,rect,format);
            using(var brush=new SolidBrush(fill))g.FillPath(brush,path);
            if(outlineWidth>0)using(var pen=new Pen(outline,outlineWidth))g.DrawPath(pen,path);
        }
    }
    protected override void OnPaint(PaintEventArgs e){
        var g=e.Graphics;
        g.Clear(BackColor);
        if(Width<=0 || Height<=0)return;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.PixelOffsetMode=PixelOffsetMode.HighQuality;
        g.CompositingQuality=CompositingQuality.HighQuality;
        g.ScaleTransform(Width/220f,Height/500f);

        using(var outer=Outline())
        using(var jade=JadeBrush())
        using(var gold=GoldBrush())
        using(var pen=new Pen(gold,3f)){
            g.FillPath(jade,outer);
            pen.LineJoin=LineJoin.Round;
            g.DrawPath(pen,outer);
        }
        using(var inner=SlipPath(12,13,176,487,140,48,452))
        using(var pen=new Pen(Color.FromArgb(0xC9,0xA4,0x5F),1.2f)){
            g.DrawPath(pen,inner);
        }
        using(var hairline=SlipPath(19,20,169,480,137,51,449))
        using(var pen=new Pen(Color.FromArgb(0x80,0x66,0x3C),0.8f)){
            g.DrawPath(pen,hairline);
        }

        using(var box=RoundRect(38,163,116,170,4))
        using(var fill=new SolidBrush(Color.FromArgb(0x10,0x2D,0x23)))
        using(var pen=new Pen(Color.FromArgb(0xD0,0xAE,0x69),1.5f)){
            g.FillPath(fill,box);
            pen.LineJoin=LineJoin.Round;
            g.DrawPath(pen,box);
        }
        using(var innerBox=RoundRect(45,170,102,156,2))
        using(var pen=new Pen(Color.FromArgb(0x88,0x6C,0x3F),0.9f)){
            g.DrawPath(pen,innerBox);
        }
        DrawCentered(g,"策",MainFamily,86f,new RectangleF(38,181,116,136),
            Color.FromArgb(0xF0,0xDF,0xBB),Color.FromArgb(0xA9,0x87,0x4F),0.5f);

    }
}
class Window : Tool {
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h,uint cmd);
    [DllImport("user32.dll",SetLastError=true)] static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int height,uint flags);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    delegate bool WindowVisitor(IntPtr h,IntPtr unused);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowVisitor visit,IntPtr unused);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h,out Rect r);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsChild(IntPtr hParent,IntPtr hChild);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [StructLayout(LayoutKind.Sequential)] struct Rect {public int L,T,R,B;}
    readonly WebView2 web=new WebView2{Dock=DockStyle.Fill,DefaultBackgroundColor=Color.FromArgb(20,17,15)};
    readonly Tool tab=new Tool();
    readonly JadeTab mark=new JadeTab{Dock=DockStyle.Fill};
    readonly EdgeDrawer drawer=new EdgeDrawer();
    readonly Stopwatch clock=Stopwatch.StartNew();
    readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer{Interval=45};
    static string mod,data;
    Obj catalog;
    // Resolve inside this profile only. Never search PATH or a different profile.
    static string SolverDir(string assistant){
        // Public 1.0.3 ships its own solver/data under neutral names so it can
        // run without com.yx.canju and coexist with the original canju mod.
        var bundled=Path.Combine(assistant,"bundled");
        if(File.Exists(Path.Combine(bundled,"native","YxBattleSimBundled.dll")) &&
           File.Exists(Path.Combine(bundled,"data","battle_config.json")) &&
           File.Exists(Path.Combine(bundled,"data","card_effects.json"))){
            Log("solver bundled "+assistant);
            return bundled;
        }
        const string id="com.yx.canju";
        var parent=Directory.GetParent(assistant).FullName;
        foreach(var dir in Directory.GetDirectories(parent).OrderByDescending(d=>Path.GetFileName(d)==id)){
            var path=Path.Combine(dir,"manifest.json");
            if(!File.Exists(path))continue;
            Obj manifest;
            try{manifest=Json.ParseObject(File.ReadAllText(path));}
            catch{continue;}
            if(manifest==null || Json.GetString(manifest,"id","")!=id)continue;
            var libs=Json.GetArray(manifest,"natives");
            if(libs==null || !libs.OfType<Obj>().Any(x=>Json.GetString(x,"name","")=="solver" &&
                Json.GetString(x,"path","").Replace((char)92,'/')=="native/YxBattleSim.dll"))
                throw new InvalidDataException("残局求解的 solver 路径已变化，请检查前置版本");
            Log("solver "+id+" "+Json.GetString(manifest,"version","?")+" "+dir);
            return dir;
        }
        throw new DirectoryNotFoundException("请在当前配置安装并启用「残局求解」");
    }
    static Obj LiveCatalog(){
        var source=Json.ParseObject(File.ReadAllText(Path.Combine(mod,"assets","cards.json")));
        var old=Json.GetObject(source,"cards");
        var current=new Obj();
        foreach(var pair in Worker.BattleCards){
            if(!(pair.Value is Obj row) || !int.TryParse(pair.Key,out int id) || id<0)continue;
            var name=Json.GetString(row,"n","");
            var level=1+(int)Json.GetNumber(row,"r",0);
            var realm=(int)Json.GetNumber(row,"lv",1);
            var item=Json.GetObject(old,pair.Key);
            if(item==null || Json.GetString(item,"name","")!=name || Json.GetNumber(item,"level",0)!=level)
                item=new Obj{{"name",name},{"level",level}};
            item["realm"]=realm;
            current[pair.Key]=item;
        }
        source["cards"]=current;
        return source;
    }
    static bool smoke;
    Process parent;EventWaitHandle stop,toggle;
    bool left,pin,hidden,ready,expanded,pane,clipped,drawerMode,loaded,exiting;
    int generation,revision;
    string live,preferences;
    long lastRead=-1000,refreshAt;
    string placeId="";long placeSentAt;
    IntPtr game;
    IntPtr lastActive;
    long inactiveSince=-1,nextRaise,lastRaiseError=-10000;
    int browserPid;
    CancellationTokenSource task;
    Task pending=Task.CompletedTask;
    static Box BoxOf(Rectangle r)=>new Box(r.Left,r.Top,r.Right,r.Bottom);
    static void Log(string s){try{File.AppendAllText(Path.Combine(data,"window.log"),DateTime.Now+" "+s+Environment.NewLine);}catch{}}
    [STAThread] static void Main(string[] args){
        string Arg(string key){var i=Array.IndexOf(args,key);return i>=0 && i+1<args.Length?args[i+1]:null;}
        mod=Arg("--mod-dir");
        if(String.IsNullOrEmpty(mod))mod=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,".."));
        mod=Path.GetFullPath(mod);
        data=Arg("--data-dir")??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"YxDamageProbe");
        Directory.CreateDirectory(data);
        try{File.Delete(Path.Combine(data,"place-request.json"));File.Delete(Path.Combine(data,"place-result.json"));}catch{}
        try{
            smoke=args.Contains("--smoke");
            SetProcessDpiAwarenessContext(new IntPtr(-4));
            Application.EnableVisualStyles();
            using(var app=new Window(Arg("--parent-pid"))){
                Application.Run(app);
            }
        }catch(Exception e){Log(e.ToString());Environment.ExitCode=1;}
    }
    Window(string pid){
        Text="弈 · 出牌参谋";Size=new Size(460,820);Location=new Point(-20000,-20000);
        if(pid!=null){
            parent=Process.GetProcessById(int.Parse(pid));
            string end="-"+pid+"-"+Process.GetCurrentProcess().Id;
            stop=EventWaitHandle.OpenExisting(@"Local\YxDamageProbeStop"+end);
            toggle=EventWaitHandle.OpenExisting(@"Local\YxDamageProbeToggle"+end);
        }
        preferences=Path.Combine(data,"dock.txt");
        string pref=File.Exists(preferences)?File.ReadAllText(preferences):"right";
        left=pref.Contains("left");pin=pref.Contains("pin");
        tab.BackColor=Color.FromArgb(11,33,26);
        tab.Controls.Add(mark);
        mark.MouseEnter+=(s,e)=>OpenBookmark();
        mark.MouseDown+=(s,e)=>{if(e.Button==MouseButtons.Left)OpenBookmark();};
        Controls.Add(web);
        timer.Tick+=(s,e)=>{try{Tick();}catch(Exception ex){Log(ex.Message);Close();}};
        Shown+=async(s,e)=>{
            timer.Start();
            try{
                Worker.Init(SolverDir(mod));
                catalog=LiveCatalog();
                var env=await CoreWebView2Environment.CreateAsync(null,Path.Combine(data,"WebView2"));
                if(exiting)return;
                await web.EnsureCoreWebView2Async(env);
                var core=web.CoreWebView2;
                browserPid=(int)core.BrowserProcessId;
                // Serve only the two named local fonts. Never map the WPS directory or fetch a font remotely.
                const string fontUrl="https://damage-font.invalid/numerals.ttf";
                const string heroUrl="https://damage-font.invalid/hero.ttf";
                core.AddWebResourceRequestedFilter(heroUrl,CoreWebView2WebResourceContext.All);
                core.AddWebResourceRequestedFilter(fontUrl,CoreWebView2WebResourceContext.All);
                core.WebResourceRequested+=(o,a)=>{
                    if(a.Request.Uri!=fontUrl && a.Request.Uri!=heroUrl)return;
                    try{
                        var path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                            "kingsoft","office6","docerFonts",a.Request.Uri==heroUrl?"汉仪程行简.ttf":"汉仪书魂体简.ttf");
                        if(File.Exists(path)){
                            var font=new MemoryStream(File.ReadAllBytes(path),false);
                            a.Response=env.CreateWebResourceResponse(font,200,"OK",
                                "Content-Type: font/ttf\r\nAccess-Control-Allow-Origin: *\r\nCache-Control: no-store");
                            return;
                        }
                    }catch(Exception ex){Log("Local numerals: "+ex.Message);}
                    a.Response=env.CreateWebResourceResponse(null,404,"Not Found","");
                };
                core.Settings.AreDefaultContextMenusEnabled=false;
                core.Settings.AreDevToolsEnabled=false;
                core.Settings.AreHostObjectsAllowed=false;
                core.Settings.IsStatusBarEnabled=false;
                core.NewWindowRequested+=(o,a)=>a.Handled=true;
                bool initial=true;
                core.NavigationStarting+=(o,a)=>{
                    // NavigateToString starts at about:blank/data:text/html; everything else is external.
                    if(!initial || (a.Uri!="about:blank" && !a.Uri.StartsWith("data:text/html")))a.Cancel=true;
                    initial=false;
                };
                core.WebMessageReceived+=(o,a)=>{try{Receive(a.WebMessageAsJson);}catch(Exception ex){Log(ex.ToString());Send(new {error=ex.Message});}};
                core.ProcessFailed+=(o,a)=>Log(a.ProcessFailedKind.ToString());
                core.NavigateToString(File.ReadAllText(Path.Combine(mod,"assets","damage.html")));
                if(smoke)SmokeTest(core);
            }catch(Exception ex){
                Log(ex.ToString());Environment.ExitCode=2;
                if(!smoke)MessageBox.Show("出牌参谋启动失败。"+ex.Message,"PlayAdvisor",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                Close();
            }
        };
        FormClosing+=(s,e)=>{exiting=true;timer.Stop();CancelJob();tab.Close();};
    }
    void Send(object obj){if(ready && !exiting)web.CoreWebView2.PostWebMessageAsJson(Json.Serialize(obj));}
    void LayoutInfo()=>Send(new {dock=true,left,pin,drawerMode});
    void CancelJob(){generation++;task?.Cancel();}
    readonly Dictionary<int,Tuple<string,object>> completed=new Dictionary<int,Tuple<string,object>>();

    // Order-independent signature for the complete input of one search.
    // force never takes part: it only asks to recompute with the same input.
    static void SortKeys(object x){
        if(x is Obj map){
            foreach(var k in map.Keys.ToArray())SortKeys(map[k]);
            var entries=map.OrderBy(k=>k.Key,StringComparer.Ordinal).ToList();
            map.Clear();foreach(var kv in entries)map[kv.Key]=kv.Value;
        }else if(x is List<object> list)foreach(var v in list)SortKeys(v);
    }
    static List<object> Pool(Obj me){
        var all=new List<object>(Json.GetArray(me,"cards"));
        all.AddRange(Json.GetArray(me,"handCards")??new List<object>());
        return all;
    }
    // Include every simulation field except the split between board and hand.
    // Card IDs encode level. Retain duplicates and the number of unlocked slots.
    static string BattleKey(Obj packet){
        if(Json.GetString(packet,"status","")!="ready")return null;
        var req=Json.ParseObject((string)packet["request"]);
        var me=Json.GetObject(req,"me");
        var strategies=Json.GetArray(me,"xianMoStrategies")??new List<object>();
        // A rune slot is a search decision, not a new problem.  Moving our own
        // rune must not change the battle key / clear completed results (and
        // must not ask the player to recalculate).
        var ownRuneSlots=Json.GetObject(me,"xianMoTempDatas");
        if(ownRuneSlots!=null)foreach(int runeId in Race.RuneIds)ownRuneSlots.Remove(runeId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var board=Json.GetArray(me,"cards");
        var all=Pool(me);
        req["openSlots"]=board.Count;
        // These effects use the remaining hand order or a card from it.
        if(!strategies.Any(v=>{int id=Convert.ToInt32(v);return id==5013||id==5014||id==35003;})){
            me["cards"]=all.Select(x=>Convert.ToInt32(x)).Where(x=>x>0).OrderBy(x=>x).Cast<object>().ToList();
            me.Remove("handCards");
        }
        // 命元变化只刷新实时状态，不算新题，也不能打断正在进行的计算。
        me.Remove("life");
        var keyFoe=Json.GetObject(req,"foe");
        if(keyFoe!=null)keyFoe.Remove("life");
        var key=new Obj(packet);
        key.Remove("caption");key.Remove("handCount");key.Remove("historyBoards");key.Remove("debug");
        var keyStats=Json.GetObject(key,"stats");
        if(keyStats!=null){keyStats=new Obj(keyStats);keyStats.Remove("life");key["stats"]=keyStats;}
        key["request"]=req;
        // Work on a deep copy as the original packet is still sent to the UI.
        key=Json.ParseObject(Json.Serialize(key));
        SortKeys(key);
        return Json.Serialize(key);
    }
    static string InputKey(string snapshot,Obj cmd){
        var inputs=new Obj(cmd);
        inputs.Remove("warm");inputs.Remove("force");inputs.Remove("op");inputs.Remove("revision");
        inputs.Remove("battleKind");inputs.Remove("budgetMs");
        var packet=Json.ParseObject(snapshot);
        var held=Pool(Json.GetObject(Json.ParseObject((string)packet["request"]),"me"));
        var rules=Json.GetArray(cmd,"rules");var moves=Json.GetArray(cmd,"moves");
        if(rules!=null && moves!=null && rules.Count==held.Count && moves.Count==held.Count){
            var bindings=new List<string>();
            for(int i=0;i<held.Count;i++){
                int rule=Convert.ToInt32(rules[i]),move=Convert.ToInt32(moves[i]);
                if(rule!=0 || move!=0)bindings.Add(held[i]+"/"+rule+"/"+move);
            }
            bindings.Sort(StringComparer.Ordinal);
            inputs.Remove("rules");inputs.Remove("moves");inputs["bindings"]=bindings;
        }
        SortKeys(inputs);
        return Json.Serialize(inputs);
    }
    string CacheSignature(Obj cmd)=>InputKey(live,cmd);
    static string BattleKind(Obj cmd){return Json.GetString(cmd,"battleKind","game")=="sandbag"?"sandbag":"game";}
    static int CacheSlot(int mode,string kind)=>(mode*2)+(kind=="sandbag"?1:0);
    void QueryCache(Obj cmd){
        int mode=Convert.ToInt32(cmd["mode"]);
        string kind=BattleKind(cmd);
        int slot=CacheSlot(mode,kind);
        bool fresh=live!=null && Convert.ToInt32(cmd["revision"])==revision;
        Tuple<string,object> entry=null;
        if(fresh && mode>=0 && mode<BattleMode.Count){
            string signature=CacheSignature(cmd);
            if(!completed.TryGetValue(slot,out entry) || entry.Item1!=signature)entry=null;
        }
        Send(new {query=new Obj{{"mode",mode},{"kind",kind},{"hit",entry!=null},
            {"result",entry==null?null:entry.Item2}}});
    }
    void Compute(Obj cmd,int mode,string signature,string kind){
        var token=(task=new CancellationTokenSource()).Token;
        int key=generation;
        string snapshot=live;
        var previous=pending;
        try{
            var t=Task.Run(async()=>{
                await previous;
                token.ThrowIfCancellationRequested();
                return Worker.Run(snapshot,cmd,token,msg=>{
                    if(!exiting)BeginInvoke(new Action(()=>{if(key==generation)Send(new {progress=msg,mode,kind});}));
                },view=>{
                    if(!exiting){
                        try{BeginInvoke(new Action(()=>{if(key==generation)Send(new {partial=view,mode,kind});}));}
                        catch(ObjectDisposedException){}
                    }
                });
            },token);
            pending=t.ContinueWith(_=>{});
            t.ContinueWith(completedTask=>{
                if(exiting)return;
                try{BeginInvoke(new Action(()=>{
                    if(key!=generation)return;
                    if(completedTask.IsCanceled)return;
                    if(completedTask.IsFaulted){
                        Send(new {error=completedTask.Exception.GetBaseException().Message,mode,kind});
                        return;
                    }
                    object result=completedTask.Result;
                    var resultObj=Json.ParseObject(Json.Serialize(result));
                    if(signature!=null && (Json.GetArray(resultObj,"plans")?.Count??0)>0){
                        completed[CacheSlot(mode,kind)]=Tuple.Create(signature,result);
                        if(kind=="game"){
                            var sandbag=Json.GetObject(resultObj,"sandbag");
                            int sbSlot=CacheSlot(mode,"sandbag");
                            if(sandbag!=null && (!completed.TryGetValue(sbSlot,out var oldSb)||oldSb.Item1!=signature))
                                completed[sbSlot]=Tuple.Create(signature,(object)sandbag);
                        }
                    }
                    Send(new {result,mode,kind,cached=false});
                }));}catch(ObjectDisposedException){}
            },TaskScheduler.Default);
        }catch(OperationCanceledException){}
        catch(Exception e){if(key==generation)Send(new {error=e.Message,mode,kind});}
    }
    void Receive(string json){
        var cmd=Json.ParseObject(json);
        switch(Json.GetString(cmd,"op","")){
            case "ready":
                ready=true;LayoutInfo();
                Send(new {catalog,smoke});
                lastRead=-1000;live=null;break;
            case "side":left=!left;drawer.NotifyDockSwitched(clock.ElapsedMilliseconds,left);break;
            case "pin":pin=!pin;break;
            case "hide":hidden=true;break;
            case "expand":pane=true;drawer.ForceExpand(clock.ElapsedMilliseconds);return;
            case "shrink":pane=false;return;
            case "close":BeginInvoke(new Action(Close));return;
            case "cancel":CancelJob();return;
            case "query":QueryCache(cmd);return;
            case "place":{
                if(live==null || Convert.ToInt32(cmd["revision"])!=revision){
                    Send(new {error="对局已变化，请重新计算"});return;
                }
                if(placeId!=""){Send(new {error="上一次摆牌尚未完成"});return;}
                var sp=Json.ParseObject(live);
                if(Json.GetString(sp,"status","")!="ready"){
                    Send(new {error="当前不在备战阶段"});return;
                }
                var placeCards=Json.GetArray(cmd,"cards");
                if(placeCards==null || placeCards.Count==0){
                    Send(new {error="当前没有可摆牌的方案"});return;
                }
                try{
                    string id=Guid.NewGuid().ToString("N"),rp=Path.Combine(data,"place-result.json");
                    if(File.Exists(rp))File.Delete(rp);
                    File.WriteAllText(Path.Combine(data,"place-request.json"),
                        Json.Serialize(new Obj{{"id",id},{"cards",placeCards},{"revision",revision}}));
                    placeId=id;placeSentAt=clock.ElapsedMilliseconds;
                    Send(new {placeStarted=id});
                }catch(Exception e){Send(new {error="无法发送摆牌命令："+e.Message});}
                return;
            }
            case "test":
                if(smoke){Log("TEST "+json);Environment.ExitCode=Json.GetBool(cmd,"ok",false)?0:4;BeginInvoke(new Action(Close));}
                return;
            case "run":{
                int m=Convert.ToInt32(cmd["mode"]);
                string kind=BattleKind(cmd);
                if(live==null || Convert.ToInt32(cmd["revision"])!=revision || m<0 || m>=BattleMode.Count){
                    Send(new {error="对局已变化，请重新计算",mode=m,kind});
                    return;
                }
                string signature=CacheSignature(cmd);
                if(!Json.GetBool(cmd,"force",false) && completed.TryGetValue(CacheSlot(m,kind),out var hit) && hit.Item1==signature){
                    Send(new {result=hit.Item2,mode=m,kind,cached=true});
                    return;
                }
                CancelJob();
                Compute(cmd,m,signature,kind);
                return;
            }
            default:return;
        }
        if(!exiting)File.WriteAllText(preferences,(left?"left":"right")+(pin?" pin":""));
        LayoutInfo();
    }
    string battleKey,pendingKey,smokePacket;
    long pendingSince;
    void ReadState(){
        string path=Path.Combine(data,"battle.json");
        if(!File.Exists(path))return;
        try{
            string text=smoke && smokePacket!=null?smokePacket:File.ReadAllText(path);
            if(text==live){pendingKey=null;return;}
            var state=Json.ParseObject(text);
            string status=Json.GetString(state,"status","");
            string key=BattleKey(state);
            bool reordered=live!=null && key!=null && key==battleKey;
            // A ready placement snapshot stays on screen through transient loading /
            // dragging packets and through the battle animation. A new round's
            // ready packet (different key) or an explicit lobby packet replaces it.
            if(live!=null && battleKey!=null && key==null && status!="lobby"){pendingKey=null;return;}
            // Dragging can publish a short-lived missing card or loading packet.
            // Do not erase constraints or interrupt a search on that transient.
            if(live!=null && battleKey!=null && !reordered){
                string pending=key??text;
                if(pending!=pendingKey){pendingKey=pending;pendingSince=clock.ElapsedMilliseconds;}
                if(clock.ElapsedMilliseconds-pendingSince<450)return;
            }
            pendingKey=null;
            if(!reordered){completed.Clear();CancelJob();}
            battleKey=key;live=text;revision++;
            Send(new {state,revision,reordered});
        }catch(IOException){}
    }
    async Task<bool> JsTrue(CoreWebView2 core,string expr,int timeoutMs){
        var sw=Stopwatch.StartNew();
        while(sw.ElapsedMilliseconds<timeoutMs){
            try{
                string v=await core.ExecuteScriptAsync("!!("+expr+")");
                if(v=="true")return true;
            }catch(Exception){}
            await Task.Delay(120);
        }
        return false;
    }
    async Task<string> JsText(CoreWebView2 core,string expr){
        string v=await core.ExecuteScriptAsync(expr);
        return v??"";
    }
    // --smoke drives the production page against a temporary data directory.
    // It never runs for a normally started host and never writes to the game.
    async void SmokeTest(CoreWebView2 core){
        try{
            if(!await JsTrue(core,"window.__prod && window.__prod.state && window.__prod.state.status==='ready' && document.getElementById('hWho').textContent!=='—'",15000))
                throw new Exception("state/UI not ready");
            Log("SMOKE init "+await JsText(core,"JSON.stringify({who:document.getElementById('hWho').textContent,round:document.getElementById('hRound').textContent,hint:document.getElementById('hint').textContent,status:document.getElementById('planStatus').textContent,plans:document.querySelectorAll('#plans .plan').length})"));
            Log("SMOKE initial width="+Bounds.Width);
            await core.ExecuteScriptAsync("runSearch()");
            await Task.Delay(240);
            var initialPacket=Json.ParseObject(live);
            var moving=Json.ParseObject((string)initialPacket["request"]);
            var own=Json.GetObject(moving,"me");
            var board=Json.GetArray(own,"cards");
            var hand=Json.GetArray(own,"handCards");
            if(board.Count>=3 && hand!=null && hand.Count==0 && Convert.ToInt32(board[0])>0){
                int ticket=generation;
                int before=revision;
                smokePacket=Json.Serialize(new {status="loading"});ReadState();
                await Task.Delay(250);
                hand.Add(board[0]);board[0]=0;
                initialPacket["request"]=Json.Serialize(moving);
                initialPacket["caption"]="moved";initialPacket["handCount"]=1;
                smokePacket=Json.Serialize(initialPacket);ReadState();
                await Task.Delay(250);
                if(ticket!=generation || before==revision || !await JsTrue(core,"window.__prod.busy && window.__prod.state.handCount===1",1500))
                    throw new Exception("board to hand reset the search");
                Log("SMOKE live board->hand, loading ignored");
            }
            bool gotPartial=await JsTrue(core,"window.__prod.busy===true && window.__prod.result!==null && window.__prod.result.partial===true",16000);
            Log("SMOKE partial "+gotPartial+" "+await JsText(core,"JSON.stringify({status:document.getElementById('planStatus').textContent,plans:document.querySelectorAll('#plans .plan').length,has:window.__prod.result!==null,busy:window.__prod.busy})"));
            if(!await JsTrue(core,"window.__prod.busy===false && window.__prod.result!==null",60000))
                throw new Exception("search did not finish");
            await Task.Delay(200);
            Log("SMOKE result "+await JsText(core,"JSON.stringify({mode:window.__prod.mode,count:window.__prod.result.count,plans:window.__prod.result.plans.length,fastest:window.__prod.result.fastest,domPlans:document.querySelectorAll('#plans .plan').length,faces:document.querySelectorAll('#faces .face').length,steps:document.querySelectorAll('#steps .step').length,status:document.getElementById('planStatus').textContent,firstDmg:(document.querySelector('#plans .plan b')||{}).textContent})"));
            if(!await JsTrue(core,"!/(上次交手记录|最近记录|刻纹组合|护体位置)/.test(document.getElementById('runes')?.innerText||'')",1500))
                throw new Exception("unexpected rune hints");
            Log("SMOKE no rune prompts on main");
            Log("SMOKE numeral font "+await JsText(core,@"JSON.stringify({
                loaded:[...document.fonts].map(f=>[f.family,f.status]),
                career:$('hCareer').textContent,
                fit:['.mast','.sec-head','.quick button','.modes button','#solve'].every(q=>{const e=document.querySelector(q);return e&&e.scrollWidth<=e.clientWidth}),
                hero:document.fonts.check('16px DamageHero','炎雪化神'),
                digits:document.fonts.check('25px DamageNumerals','0123456789①②③'),
                styles:['#hp','#hRound','.face i','.plan b','#planStatus','#hint','#hWho','#hRealm','#hCareer','.trainLabel','.modes button','.quick button','#solve'].map(q=>{const s=getComputedStyle(document.querySelector(q));return [s.fontFamily.split(',')[0],s.fontSize]})
            })"));
            string typography=await JsText(core,@"(()=>{
                const st=$('planStatus'),hint=$('hint'),saved=[busy,busyText,hint.textContent];
                const widths=[];
                try{
                    busy=true;
                    for(const t of ['加时验算 651 / 681（19s / 20s）','加时搜索 10（19s / 20s）','复核对方刻纹','仍在计算…']){
                        busyText=t;renderPlans();
                        widths.push([st.textContent,st.scrollWidth,st.clientWidth]);
                        if(st.scrollWidth>st.clientWidth||st.offsetHeight>19)return 'overflow';
                    }
                    for(const text of hints){
                        hint.textContent=text;
                        if(hint.scrollWidth>hint.clientWidth||hint.offsetHeight>19)return 'wrapped';
                    }
                    return JSON.stringify(widths);
                }finally{[busy,busyText,hint.textContent]=saved;renderPlans()}
            })()");
            Log("SMOKE typography "+typography);
            if(typography.Contains("overflow")||typography.Contains("wrapped")||typography=="null")
                throw new Exception("status or hint did not fit");
            await core.ExecuteScriptAsync("showEffects()");
            Log("SMOKE history "+await JsText(core,"JSON.stringify([document.getElementById('history')?.innerText,warmBoards(),document.getElementById('history')?.scrollWidth,document.getElementById('history')?.clientWidth])"));
            await core.ExecuteScriptAsync("closeSheet()");
            await Task.Delay(350);
            if(smokePacket!=null){
                int ticket=generation;
                var taskResult=await JsText(core,"JSON.stringify(window.__prod.result)");
                hand.Add(board[1]);board[1]=0;hand.Reverse();
                initialPacket["request"]=Json.Serialize(moving);
                initialPacket["handCount"]=hand.Count;smokePacket=Json.Serialize(initialPacket);ReadState();
                await Task.Delay(260);
                smokePacket=null;ReadState();
                await Task.Delay(260);
                if(ticket!=generation || taskResult!=await JsText(core,"JSON.stringify(window.__prod.result)") || !completed.ContainsKey(0))
                    throw new Exception("card rearrangement dropped results");
                Log("SMOKE reordered hand, restored board, result retained");
            }
            await core.ExecuteScriptAsync("document.querySelectorAll('#orders button')[2].click();document.querySelectorAll('#modes button')[1].click()");
            if(!await JsTrue(core,"window.__prod.mode===9 && document.querySelectorAll('#modes button').length===4 && document.querySelectorAll('#orders button').length===3",3000))
                throw new Exception("order selection failed");
            await Task.Delay(500);
            Log("SMOKE switch1 "+await JsText(core,"window.__prod.mode+'|'+window.__prod.busy+'|'+(window.__prod.result===null)+'|'+document.getElementById('planStatus').textContent"));
            await core.ExecuteScriptAsync("runSearch()");
            if(!await JsTrue(core,"window.__prod.busy===false && window.__prod.result!==null && window.__prod.mode===9",60000))
                throw new Exception("mode1 search did not finish");
            await Task.Delay(200);
            await core.ExecuteScriptAsync("switchMode(0)");
            if(!await JsTrue(core,"window.__prod.mode===0 && window.__prod.result!==null",4000))
                throw new Exception("cached mode0 result not restored");
            await Task.Delay(150);
            Log("SMOKE cacheback "+await JsText(core,"document.getElementById('planStatus').textContent"));
            int w0=Bounds.Width;
            await core.ExecuteScriptAsync("conditions()");
            await Task.Delay(500);
            int w1=Bounds.Width;
            Log("SMOKE constraints "+await JsText(core,"JSON.stringify({cond:document.querySelectorAll('.rlist li').length,req:document.querySelectorAll('#req button').length,runes:document.querySelectorAll('#runeRule select').length,sheet:document.getElementById('sheet').hidden})")+" width "+w0+"->"+w1);
            if(w1<=w0)throw new Exception("expand did not widen window");
            bool initialLeft=left;
            for(int n=0;n<3;n++){
                bool expected=n==1?!initialLeft:initialLeft;
                if(n>0)await core.ExecuteScriptAsync("document.getElementById('side').click()");
                string geometry="(()=>{const b=document.body.classList.contains('left'),a=document.querySelector('#shell').getBoundingClientRect(),s=document.querySelector('#sheet').getBoundingClientRect();return b==="+(expected?"true":"false")+" && (innerWidth<=735 || (b?Math.abs(s.left-a.right):Math.abs(s.right-a.left))<3) && [...document.querySelectorAll('.quick button')].every(x=>getComputedStyle(x,b?'::after':'::before').content.includes(b?'›':'‹'))})()";
                if(!await JsTrue(core,geometry,3000))throw new Exception("sheet docking or direction mismatch");
                Log("SMOKE pane dock="+(expected?"left":"right")+" geometry and arrows OK");
            }
            await core.ExecuteScriptAsync("chooseMove(0)");
            await Task.Delay(150);
            await core.ExecuteScriptAsync("(function(){var b=document.querySelectorAll('#choices button'); if(b.length>1)b[1].click();})()");
            await Task.Delay(250);
            Log("SMOKE pick "+await JsText(core,"JSON.stringify({moves:window.__prod.moves[0],count:document.querySelectorAll('#choices button').length,sheetOpen:!document.getElementById('sheet').hidden})"));
            await core.ExecuteScriptAsync("showEffects()");
            await Task.Delay(200);
            Log("SMOKE effects "+await JsText(core,"document.getElementById('list').innerText.slice(0,120)"));
            await core.ExecuteScriptAsync("closeSheet()");
            await Task.Delay(500);
            Log("SMOKE shrunk width="+Bounds.Width);
            await core.ExecuteScriptAsync("(function(){runSearch();switchMode(2)})()");
            await Task.Delay(700);
            Log("SMOKE cancel "+await JsText(core,"JSON.stringify({mode:window.__prod.mode,busy:window.__prod.busy,has:window.__prod.result!==null})"));
            Log("SMOKE OK");
            Environment.ExitCode=0;
        }catch(Exception e){
            Log("SMOKE FAIL "+e);
            Environment.ExitCode=5;
        }
        try{BeginInvoke(new Action(Close));}catch{}
    }
    void PollPlacement(long now){
        if(placeId=="")return;
        string path=Path.Combine(data,"place-result.json");
        if(File.Exists(path)){
            try{
                var r=Json.ParseObject(File.ReadAllText(path));
                if(Json.GetString(r,"id","")!=placeId)return;
                placeId="";
                try{File.Delete(path);}catch{}
                Send(new {placeResult=r});
            }catch{}
            return;
        }
        if(now-placeSentAt>30000){
            string id=placeId;placeId="";
            Send(new {placeResult=new Obj{{"id",id},{"ok",false},{"message","摆牌超时：游戏没有响应"}}});
        }
    }
    void OpenBookmark(){
        if(exiting || !tab.Visible || !drawer.InDrawerMode)return;
        drawer.ForceExpand(clock.ElapsedMilliseconds);
        nextRaise=0;
        timer.Interval=16;
    }
    // Keep the floating window's hit/visible shape on the same rounded
    // jade-slip outline that JadeTab paints natively.
    static void ShapeTab(Control target){
        if(target.Width<=0 || target.Height<=0)return;
        float sx=target.Width/220f,sy=target.Height/500f;
        using(var path=JadeTab.Outline())
        using(var transform=new Matrix()){
            transform.Scale(sx,sy);
            path.Transform(transform);
            var old=target.Region;
            target.Region=new Region(path);
            old?.Dispose();
        }
    }
    // Unity can own several top-level windows during display mode changes.
    IntPtr GameWindow(){
        IntPtr largest=IntPtr.Zero;
        long area=0;
        int pid=parent.Id;
        EnumWindows((h,unused)=>{
            GetWindowThreadProcessId(h,out int id);
            if(id==pid && IsWindowVisible(h) && !IsIconic(h) && GetWindowRect(h,out var r)){
                int w=r.R-r.L,ht=r.B-r.T;
                if(w>=300 && ht>=240 && (long)w*ht>area){largest=h;area=(long)w*ht;}
            }
            return true;
        },IntPtr.Zero);
        return largest;
    }
    bool InGame(IntPtr active){
        for(int depth=0;depth<16 && active!=IntPtr.Zero;depth++,active=GetWindow(active,4)){
            GetWindowThreadProcessId(active,out int pid);
            if(pid==parent.Id || active==Handle || active==tab.Handle ||
               (browserPid!=0 && pid==browserPid) || IsChild(Handle,active) || IsChild(tab.Handle,active))return true;
        }
        return false;
    }
    void RaiseTool(Form tool,long now){
        // HWND_TOPMOST, NOSIZE | NOMOVE | NOACTIVATE. Never move focus out of Unity.
        if(!SetWindowPos(tool.Handle,new IntPtr(-1),0,0,0,0,0x13) && now-lastRaiseError>=10000){
            Log("drawer raise failed "+Marshal.GetLastWin32Error());lastRaiseError=now;
        }
    }
    void Tick(){
        long now=clock.ElapsedMilliseconds;
        if(smoke && now>180000){Log("smoke timeout");Environment.ExitCode=3;Close();return;}
        if(parent!=null && (stop.WaitOne(0)||parent.HasExited)){Close();return;}
        if(toggle!=null && toggle.WaitOne(0)){
            if(hidden){hidden=false;drawer.ForceExpand(now);}
            else if(drawerMode && !pin)drawer.ForceToggle(now);
            else hidden=true;
        }
        if(ready && now-lastRead>200){lastRead=now;ReadState();}
        PollPlacement(now);
        if(parent!=null && now>=refreshAt){game=GameWindow();refreshAt=now+500;}
        IntPtr active=GetForegroundWindow();
        Rect r=default;
        if(hidden || (parent!=null && (game==IntPtr.Zero || IsIconic(game) || !GetWindowRect(game,out r) || !InGame(active)))){
            lastActive=IntPtr.Zero;
            if(inactiveSince<0)inactiveSince=now;
            if(!hidden && now-inactiveSince<180)return;
            if(Visible)Hide();if(tab.Visible)tab.Hide();timer.Interval=100;return;
        }
        inactiveSince=-1;
        bool raise=parent!=null && (active!=lastActive || now>=nextRaise);
        if(raise){nextRaise=now+1000;lastActive=active;}
        var screen=parent==null?Screen.PrimaryScreen:Screen.FromHandle(game);
        var bounds=BoxOf(screen.Bounds);var work=BoxOf(screen.WorkingArea);
        var box=parent==null?work:new Box(r.L,r.T,r.R,r.B);
        var cursor=Cursor.Position;
        var input=new DrawerInput(now,parent==null,bounds,work,box,GetDpiForWindow(parent==null?Handle:game)/96.0,
            left,cursor.X,cursor.Y,MouseButtons!=MouseButtons.None,pin||pane,false);
        var f=drawer.Step(input);
        if(drawerMode!=f.DrawerMode){drawerMode=f.DrawerMode;LayoutInfo();}
        if(!loaded && ready){loaded=true;drawer.ForceExpand(now);}
        timer.Interval=f.Animating?16:45;
        if(f.PanelVisible){
            // Opening a side sheet asks for a wider window (460 -> 898 DIP):
            // Keep the main column docked and expand towards the screen interior.
            int width=pane?Math.Min(bounds.Width,(int)Math.Round(f.PanelWidth*898.0/460)):f.PanelWidth;
            int px=!pane?f.PanelX:left?Math.Min(f.PanelX,bounds.R-width):Math.Max(bounds.L,f.PanelX-(width-f.PanelWidth));
            Rectangle dest=new Rectangle(px,f.PanelY,width,f.PanelHeight);
            if(Bounds!=dest)Bounds=dest;
            if(f.Animating || clipped){
                var old=Region;
                Region=f.Animating?new Region(new Rectangle(f.ClipL,0,f.ClipR-f.ClipL,f.PanelHeight)):null;
                old?.Dispose();
                clipped=f.Animating;
            }
            bool opening=!Visible;
            if(opening)Show();
            if(parent!=null && (opening || (raise && active==game)))RaiseTool(this,now);
        }else if(Visible)Hide();
        expanded=f.Expanded;
        if(f.TabVisible){
            var b=f.TabBox;
            var dest=new Rectangle(b.L,b.T,b.Width,b.Height);
            if(tab.Bounds!=dest){tab.Bounds=dest;ShapeTab(tab);}
            bool showing=!tab.Visible;
            if(showing)tab.Show();
            if(parent!=null && (showing || (raise && active==game)))RaiseTool(tab,now);
        }else if(tab.Visible)tab.Hide();
    }
}
}
