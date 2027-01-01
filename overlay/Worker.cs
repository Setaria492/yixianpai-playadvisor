using System;
using System.Text;
using System.Threading;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Web.Script.Serialization;
using System.Runtime.InteropServices;
using System.IO;
using Obj=System.Collections.Generic.Dictionary<string,object>;
using Items=System.Collections.Generic.List<object>;
using Yx.Shared;
using static DamageProbe.Prediction;

namespace Yx.Shared {
 public static class Json {
    static JavaScriptSerializer Codec()=>new JavaScriptSerializer{MaxJsonLength=32000000};
    static object Normalize(object x){
        if(x is object[] a)return a.Select(Normalize).ToList();
        if(x is Obj map)foreach(var k in map.Keys.ToArray())map[k]=Normalize(map[k]);
        return x;
    }
    public static Obj ParseObject(string text)=>(Obj)Normalize(Codec().DeserializeObject(text));
    public static string Serialize(object x)=>Codec().Serialize(x);
    public static Items GetArray(Obj x,string k)=>x.TryGetValue(k,out var v)?v as Items:null;
    public static Obj GetObject(Obj x,string k)=>x.TryGetValue(k,out var v)?v as Obj:null;
    public static string GetString(Obj x,string k,string fallback)=>x.TryGetValue(k,out var v)?v as string??fallback:fallback;
    public static bool GetBool(Obj x,string k,bool fallback)=>x.TryGetValue(k,out var v)?Convert.ToBoolean(v):fallback;
    public static double GetNumber(Obj x,string k,double fallback)=>x.TryGetValue(k,out var v)?Convert.ToDouble(v):fallback;
 }
}
namespace DamageProbe {
 // Public 1.0.4: the host only predicts one already-chosen player board against
 // a fixed set of public-history opponent boards.  There is deliberately no
 // solve/search entry here, no candidate generation and no placement command.
 static class Worker {
    // Compact native predict replies only. Unknown formats use the normal codec.
    sealed class CompactReply {
        readonly string s;
        int pos;
        CompactReply(string text){s=text;}
        public static Obj Parse(string text){
            var reader=new CompactReply(text);
            try{
                if(reader.Value(0) is Obj result && reader.pos==text.Length)return result;
            }catch(FormatException){}
            return Json.ParseObject(text);
        }
        char Peek()=>pos<s.Length?s[pos]:'\0';
        bool Eat(char c){if(Peek()!=c)return false;pos++;return true;}
        void Need(char c){if(!Eat(c))throw new FormatException();}
        string Str(){
            Need('"');
            int begin=pos;
            StringBuilder buf=null;
            while(pos<s.Length){
                char c=s[pos++];
                if(c=='"'){
                    int len=pos-1-begin;
                    return buf==null?s.Substring(begin,len):buf.Append(s,begin,len).ToString();
                }
                if(c<' ')throw new FormatException();
                if(c!='\\')continue;
                if(buf==null)buf=new StringBuilder();
                buf.Append(s,begin,pos-1-begin);
                Need('u');
                if(pos+4>s.Length || !ushort.TryParse(s.Substring(pos,4),System.Globalization.NumberStyles.AllowHexSpecifier,
                    System.Globalization.CultureInfo.InvariantCulture,out ushort value))throw new FormatException();
                buf.Append((char)value);
                pos+=4;begin=pos;
            }
            throw new FormatException();
        }
        object Value(int depth){
            if(depth>32)throw new FormatException();
            if(Eat('{')){
                var map=new Obj();
                if(!Eat('}')){
                    do{string k=Str();Need(':');map[k]=Value(depth+1);}while(Eat(','));
                    Need('}');
                }
                return map;
            }
            if(Eat('[')){
                var list=new Items();
                if(!Eat(']')){
                    do{list.Add(Value(depth+1));}while(Eat(','));
                    Need(']');
                }
                return list;
            }
            if(Peek()=='"')return Str();
            if(Eat('t')){Need('r');Need('u');Need('e');return true;}
            if(Eat('f')){Need('a');Need('l');Need('s');Need('e');return false;}
            if(Eat('n')){Need('u');Need('l');Need('l');return null;}
            bool negative=Eat('-');
            if(Peek()<'0'||Peek()>'9')throw new FormatException();
            long n=0;
            do{
                n=n*10+s[pos++]-'0';
                if(n>int.MaxValue)throw new FormatException();
            }while(Peek()>='0' && Peek()<='9');
            return negative?-(int)n:(int)n;
        }
    }

    // Bind exports only from the selected dependency. A leftover local DLL must never win.
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    static extern IntPtr LoadLibraryExW(string file,IntPtr reserved,uint flags);
    [DllImport("kernel32.dll",CharSet=CharSet.Ansi,ExactSpelling=true)]
    static extern IntPtr GetProcAddress(IntPtr module,string name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr NativeOp(byte[] data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void NativeFree(IntPtr ptr);
    static NativeOp yxmod_init,predict_start,predict_poll,predict_cancel;
    static NativeFree yxmod_free;
    static IntPtr module;
    static T Bind<T>(string name) where T:Delegate {
        var export=GetProcAddress(module,name);
        if(export==IntPtr.Zero)throw new InvalidOperationException("内置求解核接口不兼容，缺少 "+name);
        return Marshal.GetDelegateForFunctionPointer<T>(export);
    }
    static unsafe Obj Call(NativeOp op,string payload){
        IntPtr p=op(Encoding.UTF8.GetBytes(payload+"\0"));
        if(p==IntPtr.Zero)throw new Exception("内置求解核无响应");
        try{
            byte* b=(byte*)p;int n=0;
            while(b[n]!=0)n++;
            var text=Encoding.UTF8.GetString(b,n);
            var r=CompactReply.Parse(text);
            if(!Json.GetBool(r,"ok",false))throw new Exception(Json.GetString(r,"error","推演失败"));
            return r;
        }finally{yxmod_free(p);}
    }
    public static void Init(string mod){
        if(module!=IntPtr.Zero)throw new InvalidOperationException("求解库已加载，请重启助手");
        mod=Path.GetFullPath(mod);
        var dll=Path.Combine(mod,"native","YxBattleSimBundled.dll");
        var config=Path.Combine(mod,"data","battle_config.json");
        var effects=Path.Combine(mod,"data","card_effects.json");
        if(!File.Exists(dll)||!File.Exists(config)||!File.Exists(effects)){
            dll=Path.Combine(mod,"native","YxBattleSim.dll");
            config=Path.Combine(mod,"data","battle_config.json");
            effects=Path.Combine(mod,"data","card_effects.json");
        }
        foreach(var file in new[]{dll,config,effects})
            if(!File.Exists(file))throw new FileNotFoundException("内置求解核缺少 "+Path.GetFileName(file)+"，请更新或重新安装");
        var db=Json.ParseObject(File.ReadAllText(config));
        BattleCards=Json.GetObject(db,"card");
        if(BattleCards==null || BattleCards.Count==0)throw new InvalidDataException("内置求解核卡牌配置不兼容");
        // LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32
        module=LoadLibraryExW(dll,IntPtr.Zero,0x1100);
        if(module==IntPtr.Zero)throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(),"无法加载 "+Path.GetFileName(dll));
        yxmod_init=Bind<NativeOp>("yxmod_init");
        yxmod_free=Bind<NativeFree>("yxmod_free");
        predict_start=Bind<NativeOp>("predict_start");predict_poll=Bind<NativeOp>("predict_poll");predict_cancel=Bind<NativeOp>("predict_cancel");
        Call(yxmod_init,Json.Serialize(new {modDir=mod}));
    }
    public static Obj BattleCards {get;private set;}

    static Obj Job(string data,CancellationToken ct,Action tick=null,int timeoutMs=15000){
        ct.ThrowIfCancellationRequested();
        var r=Call(predict_start,data);
        string id=Json.Serialize(new {job=r["job"]});
        var timer=Stopwatch.StartNew();
        // The first poll can run before the native background thread starts.
        bool Waiting(Obj reply){
            string state=Json.GetString(reply,"state","running");
            return state=="pending" || state=="running";
        }
        while(Waiting(r)){
            if(ct.IsCancellationRequested || timer.ElapsedMilliseconds>timeoutMs){
                Call(predict_cancel,id);
                ct.ThrowIfCancellationRequested();
                throw new TimeoutException("推演超时");
            }
            r=Call(predict_poll,id);
            if(tick!=null)tick();
            if(Waiting(r))Thread.Sleep(1);
        }
        if(Json.GetString(r,"state","")!="done")throw new Exception(Json.GetString(r,"error","计算未完成 · "+Json.GetString(r,"state","未知状态")));
        return r;
    }
    static bool IsGrid(int id){return EffectNames.Get(id).EndsWith("刻纹");}
    static readonly HashSet<int> ModeSwitchXianMo=new HashSet<int>{30003,30023};

    // The UI sends separate per-side toggle maps:
    //   values = { me: { "1005":0, "13008":1, ... }, foe: { ... } }
    // Starting from the real snapshot arrays keeps every uncontrolled
    // strategy intact. Only ids named by the UI are changed. 困仙之音
    // defaults to off unless a side explicitly sets it to 1.
    static void ApplyValues(Obj side,Obj values){
        var ids=Json.GetArray(side,"xianMoStrategies");
        if(ids==null){ids=new Items();side["xianMoStrategies"]=ids;}
        var temp=Json.GetObject(side,"xianMoTempDatas");
        if(temp==null){temp=new Obj();side["xianMoTempDatas"]=temp;}
        if(values==null)return;
        var seen=new HashSet<int>();
        foreach(var pair in values){
            int id;
            if(!Int32.TryParse(pair.Key,out id))continue;
            int value=Convert.ToInt32(pair.Value);
            seen.Add(id);
            bool present=false;
            for(int i=0;i<ids.Count;i++)if(Convert.ToInt32(ids[i])==id){present=true;break;}
            if(ModeSwitchXianMo.Contains(id)){
                // values>0 is 效果1 (temp=0), values=0 is 效果2 (temp=1).
                // Never remove the strategy: both modes keep it owned.
                if(!present)ids.Add(id);
                temp[N(id)]=value>0?0:1;
                continue;
            }
            if(value>0){
                if(!present)ids.Add(id);
                if(!IsGrid(id))temp[N(id)]=0;
            }else{
                for(int i=ids.Count-1;i>=0;i--)if(Convert.ToInt32(ids[i])==id)ids.RemoveAt(i);
                temp.Remove(N(id));
            }
        }
        if(!seen.Contains(1005)){
            for(int i=ids.Count-1;i>=0;i--)if(Convert.ToInt32(ids[i])==1005)ids.RemoveAt(i);
            temp.Remove("1005");
        }
    }
    static bool Owned(Obj side,int id){
        var ids=Json.GetArray(side,"xianMoStrategies");
        if(ids!=null)foreach(var x in ids)if(Convert.ToInt32(x)==id)return true;
        return false;
    }
    static Obj Clone(Obj x)=>Json.ParseObject(Json.Serialize(x));
    static object NotApplicable(string reason)=>new {notApplicable=true,reason};

    static bool HistoryAllowed(int mode,Items cards){
        if(cards==null || cards.Count<1 || cards.Count>8)return false;
        bool any=false;
        foreach(object x in cards){
            int id=Convert.ToInt32(x);
            if(id==0)continue;
            if(!BattleCards.ContainsKey(N(id)))return false;
            any=true;
        }
        if(!any)return false;
        bool song=SimRules.HasSong(cards);
        bool dream=false;
        foreach(object x in cards)if(Convert.ToInt32(x)==348)dream=true;
        switch(mode%4){
            case 0:return !song && !dream;
            case 1:return song && !dream;
            case 2:return true;
            default:return dream;
        }
    }
    static int[] SongIds=>new[]{5000015,5010015,5020015};
    static bool FirstActionSong(Hit h){
        foreach(int id in SongIds)if(h.CountAt(1,id)>0)return true;
        return false;
    }
    static bool SelectedSongOK(Plan p){
        return (BattleMode.Last(p.mode)||FirstActionSong(p.first)) &&
               (BattleMode.First(p.mode)||FirstActionSong(p.last));
    }

    // Evaluate one fixed player board against the selected public-history
    // scenarios. The public mode never solves for a board order.
    public static object Evaluate(string raw,Obj cmd,CancellationToken ct,Action<string> status){
        ct.ThrowIfCancellationRequested();
        var packet=Json.ParseObject(raw);
        if(packet==null)throw new Exception("缺少对局快照");
        var req=Json.ParseObject(Json.GetString(packet,"request",""));
        if(req==null)throw new Exception("对局数据不完整");
        var me=Json.GetObject(req,"me");
        var foe=Json.GetObject(req,"foe");
        if(me==null || foe==null)throw new Exception("对局数据不完整");
        int mode=Convert.ToInt32(cmd["mode"]);
        if(mode<0 || mode>=BattleMode.Count)throw new Exception("检查推演模式");
        string kind=Json.GetString(cmd,"battleKind","game")=="sandbag"?"sandbag":"history";
        bool plainSandbag=kind=="sandbag" && Json.GetBool(cmd,"plainSandbag",false);
        int hp=Convert.ToInt32(Json.GetNumber(packet,"hp",115)+Json.GetNumber(cmd,"offset",0));
        if(hp<1 || hp>3000)throw new Exception("检查对手血量");
        // Same public-information guard as the old mode picker: dream mode is
        // only meaningful when the opponent is confirmed to own that xianmo.
        if(BattleMode.Dream(mode) && (Json.GetString(packet,"foeStatus","")!="matched" ||
            !Json.GetBool(Json.GetObject(Json.GetObject(packet,"effects")??new Obj(),"foe")??new Obj(),"known",false) ||
            !Owned(foe,3007)))return NotApplicable("未确认对手持有梦·天音困仙曲，梦困模式不适用");
        foe["hp"]=hp-Scenario.Base(Convert.ToInt32(foe["level"]));
        var values=Json.GetObject(cmd,"values");
        if(values!=null)ApplyValues(me,Json.GetObject(values,"me"));
        if(plainSandbag){
            // The player explicitly asked for a bare fixed sandbag. Opponent
            // runes, 困仙之音 and other xianmo assumptions are all removed.
            foe["xianMoStrategies"]=new Items();
            foe["xianMoTempDatas"]=new Obj();
        }else if(values!=null)ApplyValues(foe,Json.GetObject(values,"foe"));

        // Only reorder the player's already placed cards. No hand card may be
        // substituted in; the multiset of board cards must stay identical.
        var original=Json.GetArray(me,"cards");
        if(original==null || original.Count==0 || original.Count>8)throw new Exception("当前牌桌数据无效");
        var board=new Items(original);
        var selectedBoard=Json.GetArray(cmd,"ownCards");
        if(selectedBoard!=null){
            if(selectedBoard.Count!=original.Count)throw new Exception("牌组格数已变化，请重新评估");
            var before=original.Select(x=>Convert.ToInt32(x)).Where(x=>x>0).OrderBy(x=>x).ToArray();
            var after=selectedBoard.Select(x=>Convert.ToInt32(x)).ToArray();
            foreach(int id in after)if(id!=0 && !BattleCards.ContainsKey(N(id)))throw new Exception("牌组包含未知牌");
            var sorted=after.Where(x=>x>0).OrderBy(x=>x).ToArray();
            if(!before.SequenceEqual(sorted))throw new Exception("只能调整当前已上场牌的位置");
            board=new Items(after.Select(x=>(object)x).ToArray());
        }
        me["cards"]=board;
        if(BattleMode.Song(mode) && !SimRules.HasSong(board))
            return NotApplicable("困仙模式要求当前牌组首动打出天音困仙曲，当前牌组不适用");

        var scenarios=new List<Obj>();
        double totalWeight=0,passWeight=0,killWeight=0,endWeight=0,damageWeight=0;
        int passed=0,kills=0,randomCount=0;
        bool allSongOk=true;
        int openSlots=board.Count;

        Obj MakeScenario(Obj entry,double weight,bool sandbag){
            ct.ThrowIfCancellationRequested();
            var sc=Clone(req);
            var side=Json.GetObject(sc,"me");
            side["cards"]=new Items(board);
            var other=Json.GetObject(sc,"foe");
            if(sandbag){
                var deck=new Items(Json.GetArray(other,"cards"));
                if(BattleMode.Dream(mode)){
                    while(deck.Count<8)deck.Add(1000018);
                    if(deck.Count>7)deck[7]=348;
                }else if(BattleMode.Defense(mode)){
                    if(deck.Count>0)deck[0]=5020015;
                }
                other["cards"]=deck;
                other.Remove("handCards");
            }else{
                var ids=new List<int>();
                foreach(object x in Json.GetArray(entry,"cards"))ids.Add(Convert.ToInt32(x));
                if(ids.Count>openSlots)throw new Exception("历史牌组超过当前开放格数");
                while(ids.Count<openSlots)ids.Add(0);
                other["cards"]=new Items(ids.Cast<object>().ToArray());
                // Only the public board order is used. Never infer the missing
                // opponent hand or copy a hidden hand into the simulation.
                other.Remove("handCards");
            }
            sc.Remove("historicalDeck");
            sc["useClientTemporaryCardTiming"]=true;
            return sc;
        }

        void Record(Obj entry,double weight,string label,bool sandbag){
            if(weight<=0 || double.IsNaN(weight) || double.IsInfinity(weight))throw new Exception("情景权重无效");
            if(weight>1000)throw new Exception("单项情景权重不能超过 1000");
            var request=MakeScenario(entry,weight,sandbag);
            var reply=Job(Json.Serialize(request),ct);
            var plan=Plan.Read(reply,board);
            plan.mode=mode;
            bool win=plan.WonBoth();
            bool kill=plan.Both(10);
            bool songOk=!BattleMode.Song(mode) || SelectedSongOK(plan);
            if(!songOk)allSongOk=false;
            int endMove=BattleMode.First(mode)?plan.first.endMove:BattleMode.Last(mode)?plan.last.endMove:Math.Max(plan.first.endMove,plan.last.endMove);
            int damage=plan.Floor(10);
            bool random=plan.Random();
            scenarios.Add(new Obj{
                {"round",entry==null?0:Convert.ToInt32(entry["round"])},
                {"label",label},
                {"weight",weight},
                {"passed",win},
                {"killed",kill},
                {"endMove",endMove},
                {"damage",damage},
                {"random",random},
                {"firstWon",plan.first.won},
                {"lastWon",plan.last.won},
                {"songReady",songOk}
            });
            totalWeight+=weight;
            if(win){passWeight+=weight;passed++;}
            if(kill){killWeight+=weight;kills++;}
            endWeight+=weight*endMove;
            damageWeight+=weight*damage;
            if(random)randomCount++;
        }

        if(kind=="sandbag"){
            status("正在评估固定沙包");
            Record(null,1,"固定沙包",true);
        }else{
            if(Json.GetString(packet,"foeStatus","")!="matched")
                return NotApplicable("尚未匹配到对手，无法取得公开历史情景");
            int now=(int)Json.GetNumber(req,"round",0);
            var eligible=new List<Obj>();
            foreach(var item in (Json.GetArray(packet,"foeBoards")??new Items())){
                if(!(item is Obj entry))continue;
                int round=(int)Json.GetNumber(entry,"round",0);
                if(round<=0 || round>=now)continue;
                var cards=Json.GetArray(entry,"cards");
                if(!HistoryAllowed(mode,cards))continue;
                eligible.Add(entry);
            }
            eligible=eligible.OrderByDescending(x=>Json.GetNumber(x,"round",0)).ToList();
            if(eligible.Count==0)return NotApplicable("没有符合当前模式的公开历史情景；可切换为固定沙包基准");
            var requested=Json.GetArray(cmd,"scenarios");
            var chosen=new List<Tuple<Obj,double>>();
            if(requested!=null){
                foreach(var item in requested){
                    if(!(item is Obj pick))continue;
                    int round=Convert.ToInt32(Json.GetNumber(pick,"round",0));
                    double weight=Json.GetNumber(pick,"weight",0);
                    var entry=eligible.FirstOrDefault(x=>Convert.ToInt32(x["round"])==round);
                    if(entry==null)continue;
                    if(chosen.Any(x=>Convert.ToInt32(x.Item1["round"])==round)){chosen.RemoveAll(x=>Convert.ToInt32(x.Item1["round"])==round);}
                    chosen.Add(Tuple.Create(entry,weight));
                    if(chosen.Count>=8)break;
                }
            }else{
                for(int i=0;i<eligible.Count && i<8;i++)chosen.Add(Tuple.Create(eligible[i],i==0?3.0:i==1?2.0:1.0));
            }
            if(chosen.Count==0)return NotApplicable("请至少选择一个公开历史情景");
            int done=0;
            foreach(var pick in chosen){
                ct.ThrowIfCancellationRequested();
                status("正在评估公开历史情景 "+(done+1)+" / "+chosen.Count);
                Record(pick.Item1,pick.Item2,"第"+Convert.ToInt32(pick.Item1["round"])+"轮",false);
                done++;
            }
            if(BattleMode.Song(mode) && !allSongOk)
                return NotApplicable("当前牌组的实际首动未打出天音困仙曲，困仙模式不适用");
        }
        if(totalWeight<=0)return NotApplicable("没有可评估的情景");
        return new {
            evaluation=true,kind,mode,scene=mode%4,order=mode/4,
            weightedRate=passWeight/totalWeight,
            weightedPercent=passWeight/totalWeight*100.0,
            passed,total=scenarios.Count,kills,
            weightedKills=killWeight/totalWeight,
            weightedAvgEndMove=endWeight/totalWeight,
            weightedAvgDamage=damageWeight/totalWeight,
            random=randomCount>0,randomCount,
            plainSandbag,scenarios=scenarios.ToArray()
        };
    }
 }
}
