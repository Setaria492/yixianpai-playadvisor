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
    static NativeOp yxmod_init,solve_start,solve_poll,solve_cancel,predict_start,predict_poll,predict_cancel,predict_batch;
    static NativeFree yxmod_free;
    static IntPtr module;
    static T Bind<T>(string name) where T:Delegate {
        var export=GetProcAddress(module,name);
        if(export==IntPtr.Zero)throw new InvalidOperationException("残局求解接口不兼容，缺少 "+name);
        return Marshal.GetDelegateForFunctionPointer<T>(export);
    }
    // Per counter. Each fresh prediction supplies all three cutoff results.
    const int WorstRuneCheckLimit=12;
    static unsafe Obj Call(NativeOp op,string payload){
        IntPtr p=op(Encoding.UTF8.GetBytes(payload+"\0"));
        if(p==IntPtr.Zero)throw new Exception("原版 DLL 无响应");
        try{
            byte* b=(byte*)p;int n=0;
            while(b[n]!=0)n++;
            var text=Encoding.UTF8.GetString(b,n);
            // This compact parser already falls back to Json.ParseObject for
            // any shape it does not handle; using it for every native reply
            // avoids the slower general codec on the high-frequency predict
            // start/poll traffic.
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
            if(!File.Exists(file))throw new FileNotFoundException("残局求解缺少 "+Path.GetFileName(file)+"，请更新或重新安装该前置");
        var db=Json.ParseObject(File.ReadAllText(config));
        BattleCards=Json.GetObject(db,"card");
        XianMo=Json.GetObject(db,"xianmo");
        XianMoMeta=Json.GetObject(db,"xianmo_meta");
        if(BattleCards==null || BattleCards.Count==0)throw new InvalidDataException("残局求解卡牌配置不兼容");
        Race.SetCardTypes(BattleCards);
        // LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32
        module=LoadLibraryExW(dll,IntPtr.Zero,0x1100);
        if(module==IntPtr.Zero)throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(),"无法加载残局求解的 YxBattleSim.dll");
        yxmod_init=Bind<NativeOp>("yxmod_init");
        yxmod_free=Bind<NativeFree>("yxmod_free");
        solve_start=Bind<NativeOp>("solve_start");solve_poll=Bind<NativeOp>("solve_poll");solve_cancel=Bind<NativeOp>("solve_cancel");
        predict_batch=Bind<NativeOp>("predict_batch");
        predict_start=Bind<NativeOp>("predict_start");predict_poll=Bind<NativeOp>("predict_poll");predict_cancel=Bind<NativeOp>("predict_cancel");
        Call(yxmod_init,Json.Serialize(new {modDir=mod}));
    }
    public static Obj BattleCards {get;private set;}
    public static Obj XianMo {get;private set;}
    public static Obj XianMoMeta {get;private set;}
    static Obj Job(bool search,string data,CancellationToken ct,Action tick=null,int timeoutMs=15000){
        ct.ThrowIfCancellationRequested();
        var r=Call(search?solve_start:predict_start,data);
        string id=Json.Serialize(new {job=r["job"]});
        var timer=Stopwatch.StartNew();
        // The first poll can run before the native background thread starts.
        bool Waiting(Obj reply){
            string state=Json.GetString(reply,"state","running");
            return state=="pending" || state=="running";
        }
        while(Waiting(r)){
            if(ct.IsCancellationRequested || timer.ElapsedMilliseconds>timeoutMs){
                Call(search?solve_cancel:predict_cancel,id);
                ct.ThrowIfCancellationRequested();
                throw new TimeoutException("推演超时");
            }
            r=Call(search?solve_poll:predict_poll,id);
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
    // strategy intact.  Only ids named by the UI are changed.  困仙之音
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
    // Only these 157 xianmo say “牌池加入N张X；第R轮后若没有该牌，则减1
    // 修为抽1张”.  Other battle=0/round>0 entries are reward, active-choice
    // or 道韵 effects and must not be treated as a guaranteed card in hand.
    static readonly HashSet<int> PoolGuaranteeIds=new HashSet<int>{
        5015,6001,6002,6003,6004,6005,6006,6007,6008,6009,6010,6011,6012,6013,6014,6015,6016,6017,6019,6020,6021,6022,6023,6024,7025,7124,7126,7153,12001,12002,12003,12004,12005,12006,12007,12008,12009,12010,12011,12012,12013,12014,12015,12016,12017,12018,12019,12020,12021,12022,12023,12024,12025,12026,12027,12028,12029,12030,12031,12032,12033,12034,12035,12036,12037,12038,12039,12040,14001,14002,14003,14004,14005,14006,14007,14008,14009,14010,14011,14012,14013,14014,14015,14016,14017,14018,14019,14020,14021,14022,14023,16004,16007,16008,16015,16022,17004,17020,17021,17028,17052,17059,17060,17064,17065,17069,17072,17073,17075,17076,17077,17078,17080,17081,17082,17083,17084,17085,17086,17087,17088,17089,17091,17092,17095,17102,17103,17104,17105,17106,17107,17108,17109,17110,17111,17112,20029,32001,32002,32003,32004,32005,32006,32007,32008,32009,32010,32011,32012,32013,32014,32015,32016,32017,32018,32019,32020
    };
    // “到达轮次扣修为，获得明确数量的指定牌”的确定项：id -> {cardId, copies}。
    // 含 40 条“并向牌池加入N张421”的明确主牌奖励；只补主牌，不推演额外421。
    static readonly Dictionary<int,int[]> ClearRewardCards=new Dictionary<int,int[]>{
        {3006,new[]{350,1}},{3007,new[]{348,1}},{3008,new[]{335,1}},{3009,new[]{10349,1}},{3010,new[]{10341,1}},{5002,new[]{435,1}},{6018,new[]{1000057,1}},{6025,new[]{10000064,1}},{6026,new[]{7000044,1}},{7001,new[]{1,2}},{7003,new[]{2,1}},{7004,new[]{3,2}},{7006,new[]{16,1}},{7007,new[]{15,1}},{7008,new[]{332,2}},{7009,new[]{9,1}},{7016,new[]{213,2}},{7018,new[]{5,1}},{7019,new[]{29,1}},{7020,new[]{7,2}},{7023,new[]{23,1}},{7027,new[]{31,1}},{7030,new[]{32,2}},{7033,new[]{21,1}},{7034,new[]{18,1}},{7039,new[]{74,1}},{7040,new[]{75,1}},{7041,new[]{82,1}},{7043,new[]{222,2}},{7046,new[]{383,1}},{7117,new[]{382,1}},{7125,new[]{134,1}},{7131,new[]{137,1}},{8001,new[]{430,1}},{8002,new[]{431,1}},{8003,new[]{432,1}},{8004,new[]{433,1}},{8005,new[]{434,1}},{9001,new[]{171,1}},{9002,new[]{172,1}},{9003,new[]{173,1}},{9004,new[]{174,1}},{9005,new[]{175,1}},{9006,new[]{176,1}},{9007,new[]{177,1}},{9008,new[]{178,1}},{9009,new[]{179,1}},{9010,new[]{180,1}},{9011,new[]{181,1}},{15016,new[]{46,2}},{16005,new[]{2010013,1}},{16006,new[]{3010015,1}},{16009,new[]{5010015,1}},{16010,new[]{6010013,1}},{16011,new[]{6010012,1}},{16012,new[]{8010014,1}},{16016,new[]{11010018,1}},{16017,new[]{11010021,1}},{17001,new[]{122,1}},{17002,new[]{123,1}},{17003,new[]{124,1}},{17005,new[]{126,1}},{17006,new[]{388,1}},{17007,new[]{127,1}},{17008,new[]{128,1}},{17009,new[]{129,1}},{17010,new[]{130,1}},{17011,new[]{131,1}},{17012,new[]{389,1}},{17013,new[]{132,1}},{17014,new[]{133,1}},{17015,new[]{134,1}},{17016,new[]{135,1}},{17017,new[]{136,1}},{17018,new[]{390,1}},{17019,new[]{137,1}},{17022,new[]{140,1}},{17023,new[]{391,1}},{17024,new[]{392,1}},{17025,new[]{401,1}},{17026,new[]{403,1}},{17027,new[]{407,1}},{17029,new[]{415,1}},{17030,new[]{417,1}},{17031,new[]{423,1}},{17032,new[]{422,1}},{17033,new[]{429,1}},{17050,new[]{428,1}},{17051,new[]{426,1}},{17053,new[]{425,1}},{17058,new[]{400,1}},{17066,new[]{438,2}},{17074,new[]{441,1}},{17090,new[]{416,1}},{17096,new[]{311,1}},{17097,new[]{455,1}},{17098,new[]{402,1}},{17099,new[]{1000093,1}},{17100,new[]{405,1}},{17101,new[]{456,1}},{23042,new[]{36,2}},{23055,new[]{20,2}},{23061,new[]{73,1}},{23063,new[]{221,2}},{23064,new[]{219,1}},{23065,new[]{381,2}},{23070,new[]{214,2}},{23071,new[]{13,1}},{23072,new[]{259,1}},{23088,new[]{10,2}},{25008,new[]{46,2}},{28001,new[]{99000210,1}},{30001,new[]{1,2}},{33012,new[]{20159,1}},{33013,new[]{20156,1}},{33014,new[]{20161,1}}
    };
    // 轮次解锁的“手牌基础牌 <-> 极牌”主动切换。解锁轮起按已切成极牌处理。
    static readonly HashSet<int> ActiveTransformIds=new HashSet<int>{7044,17034,17035,17036,17037,17038,17039,17040,17041,17042,17044,17045,17046,17047,17048,17049,17070,17093,17094,17113,17114,17115,17116,17117,17118};
    // 25 个“道途-…”：按“到达某境界后获得对应牌”结算。轮次→境界沿用
    // 约定：炼气1（即本轮已可用）、筑基2、金丹5、元婴8、化神11。
    static readonly HashSet<int> DaoTuIds=new HashSet<int>{
        23001,23002,23003,23004,23005,23006,23007,23008,23009,23010,23011,23012,23013,23014,23015,23016,23017,23018,23019,23020,23021,23022,23023,23024,23038
    };
    // 50 个“梦•…”：获得1张梦境牌，并在每次突破境界时把它的境界升到
    // 当前境界；梦境牌同名的五档 ID 恰好是 base + (lv-1)*10000。
    static readonly HashSet<int> DreamUpgradeIds=new HashSet<int>{
        20001,20002,20003,20004,20005,20006,20007,20008,20009,20010,20013,20014,20016,20017,20018,20019,20020,20022,20023,20024,20025,20026,20027,20028,20031,20032,20033,20035,20036,20037,20039,20040,20041,20042,20043,20044,20045,20047,20048,20049,20051,20052,20053,20054,20055,20056,20058,20059,20060,20061
    };
    static int RealmUnlockRound(int level){
        if(level<=1)return 1;
        if(level==2)return 3;
        if(level==3)return 5;
        if(level==4)return 8;
        return 11;
    }
    static int RealmAtRound(int currentRound){
        if(currentRound>=11)return 5;
        if(currentRound>=8)return 4;
        if(currentRound>=5)return 3;
        if(currentRound>=3)return 2;
        return 1;
    }
    // For those 157 pool-guarantee xianmo only, a missing card is put into the
    // simulated opponent's handCards at its xianmo_meta.round.
    static void AddXianMoGrantedCards(Obj side,int currentRound){
        var owned=Json.GetArray(side,"xianMoStrategies");if(owned==null)return;
        var cards=Json.GetArray(side,"cards")??new Items();
        var hand=Json.GetArray(side,"handCards");
        if(hand==null){hand=new Items();side["handCards"]=hand;}
        foreach(object raw in owned){
            int id=Convert.ToInt32(raw);
            var meta=Json.GetObject(XianMoMeta,N(id));
            if(meta==null || Json.GetNumber(meta,"battle",0)!=0)continue;
            int at=(int)Json.GetNumber(meta,"round",0);
            if(at<=0)continue;
            bool transform=ActiveTransformIds.Contains(id);
            if(currentRound<at && !transform)continue;
            if(PoolGuaranteeIds.Contains(id)){
                var granted=Json.GetArray(XianMo,N(id));if(granted==null)continue;
                foreach(object item in granted){
                    int card=Convert.ToInt32(item);if(card<=0)continue;
                    bool have=false;
                    foreach(object c in cards)if(Convert.ToInt32(c)==card){have=true;break;}
                    if(!have)foreach(object c in hand)if(Convert.ToInt32(c)==card){have=true;break;}
                    if(!have)hand.Add(card);
                }
            }else if(ClearRewardCards.TryGetValue(id,out int[] reward)){
                // 明确的“获得 N 张 X”：补 N 张进模拟手牌。
                for(int copy=0;copy<reward[1];copy++)hand.Add(reward[0]);
            }else if(transform){
                var granted=Json.GetArray(XianMo,N(id));if(granted==null||granted.Count<2)continue;
                int from=Convert.ToInt32(granted[0]),to=Convert.ToInt32(granted[1]);
                if(currentRound>=at){
                    int found=-1;
                    for(int i=0;i<hand.Count;i++)if(Convert.ToInt32(hand[i])==from){found=i;break;}
                    if(found>=0)hand[found]=to;
                    else if(to>0)hand.Add(to);
                }else if(granted.Count>=3 && currentRound>=Convert.ToInt32(granted[2]) && from>0){
                    // 解锁前的“到达轮次后抽1张基础牌”也有明确轮次和牌名。
                    bool hasBase=false;
                    for(int i=0;i<hand.Count;i++)if(Convert.ToInt32(hand[i])==from){hasBase=true;break;}
                    if(!hasBase)hand.Add(from);
                }
            }
        }
    }
    static void AddDaoTuCards(Obj side,int currentRound){
        var owned=Json.GetArray(side,"xianMoStrategies");if(owned==null)return;
        var cards=Json.GetArray(side,"cards")??new Items();
        var hand=Json.GetArray(side,"handCards");
        if(hand==null){hand=new Items();side["handCards"]=hand;}
        foreach(object raw in owned){
            int id=Convert.ToInt32(raw);if(!DaoTuIds.Contains(id))continue;
            var granted=Json.GetArray(XianMo,N(id));if(granted==null)continue;
            foreach(object item in granted){
                int card=Convert.ToInt32(item);if(card<=0)continue;
                var info=Json.GetObject(BattleCards,N(card));if(info==null)continue;
                if(currentRound<RealmUnlockRound((int)Json.GetNumber(info,"lv",1)))continue;
                bool have=false;
                foreach(object c in cards)if(Convert.ToInt32(c)==card){have=true;break;}
                if(!have)foreach(object c in hand)if(Convert.ToInt32(c)==card){have=true;break;}
                if(!have)hand.Add(card);
            }
        }
    }
    static void AddDreamUpgradeCards(Obj side,int currentRound){
        var owned=Json.GetArray(side,"xianMoStrategies");if(owned==null)return;
        var cards=Json.GetArray(side,"cards")??new Items();
        var hand=Json.GetArray(side,"handCards");
        if(hand==null){hand=new Items();side["handCards"]=hand;}
        int realm=RealmAtRound(currentRound);
        foreach(object raw in owned){
            int id=Convert.ToInt32(raw);if(!DreamUpgradeIds.Contains(id))continue;
            var granted=Json.GetArray(XianMo,N(id));if(granted==null||granted.Count==0)continue;
            int baseCard=Convert.ToInt32(granted[0]);if(baseCard<=0)continue;
            int card=baseCard+(realm-1)*10000;
            if(!BattleCards.ContainsKey(N(card)))continue;
            bool have=false;
            foreach(object c in cards)if(Convert.ToInt32(c)==card){have=true;break;}
            if(!have)foreach(object c in hand)if(Convert.ToInt32(c)==card){have=true;break;}
            if(!have)hand.Add(card);
        }
    }
    // 姜袭明-七星定魂: from xianmo_meta.round, an empty final grid slot is
    // treated as a 1级 七星定魂 during battle.  It is a virtual battle card,
    // not a real deck card, so only put it into the request copy.
    static void ApplyXianMoVirtualLastSlot(Obj side,int currentRound){
        if(!Race.Owned(side,30010))return;
        var meta=Json.GetObject(XianMoMeta,"30010");
        int at=meta==null?8:(int)Json.GetNumber(meta,"round",8);
        if(currentRound<at)return;
        var cards=Json.GetArray(side,"cards");if(cards==null||cards.Count==0)return;
        if(Convert.ToInt32(cards[cards.Count-1])!=0)return;
        cards[cards.Count-1]=11;
    }
    static object HitData(Hit h,int max)=>new {
        h.moves,h.hp,h.lethal,h.random,damage=h.Damage(max),
        turns=Enumerable.Range(1,Math.Min(h.moves,max)).Select(n=>new {
            cards=h.played.Where((id,i)=>h.playedAt[i]==n).ToArray(),damage=h.Damage(n)
        }).ToArray()
    };

    // Generate one common sample for all plans. Include both historical
    // configurations, then balance the individual positions of every rune.
    internal static List<int[]> Placements(int total,int[] lows,int[] spans,int[] duel,int[] recent){
        var rows=new List<int[]>();
        var used=new HashSet<string>();
        var counts=new int[spans.Length,8];
        void Add(int[] row){
            if(!used.Add(string.Join(",",row)))return;
            rows.Add(row);
            for(int i=0;i<row.Length;i++)counts[i,row[i]]++;
        }
        int[] Decode(int cursor){
            var row=new int[spans.Length];
            for(int i=0;i<spans.Length;i++){
                row[i]=lows[i]+cursor%spans[i];cursor/=spans[i];
            }
            return row;
        }
        foreach(var history in new[]{duel,recent}){
            if(history==null)continue;
            var row=(int[])history.Clone();
            for(int i=0;i<row.Length;i++)if(row[i]<0)row[i]=lows[i];
            Add(row);
        }
        if(total<=WorstRuneCheckLimit){
            for(int j=0;j<total;j++)Add(Decode(j));
            return rows;
        }
        var rng=new Random(12345);
        for(int j=rows.Count;j<WorstRuneCheckLimit;j++){
            int[] best=null;int cost=int.MaxValue;
            for(int attempt=0;attempt<48;attempt++){
                var row=new int[spans.Length];
                int score=0;
                for(int i=0;i<row.Length;i++){
                    int start=rng.Next(spans[i]),slot=lows[i]+start;
                    for(int k=1;k<spans[i];k++){
                        int pos=lows[i]+(start+k)%spans[i];
                        if(counts[i,pos]<counts[i,slot])slot=pos;
                    }
                    row[i]=slot;score+=counts[i,slot];
                }
                if(score<cost && !used.Contains(string.Join(",",row))){cost=score;best=row;}
            }
            if(best!=null)Add(best);
            else for(int k=0;k<total && rows.Count==j;k++)Add(Decode(k));
        }
        // Finish the full two-rune grid when time permits, after the balanced sample.
        if(total<=64)for(int j=0;j<total;j++)Add(Decode(j));
        return rows;
    }
    static List<int[]> RuneSamples(Race race,int[] ids,Obj history,out int total,out int[] duel,out int[] recent){
        var foe=Json.GetObject(race.request,"foe");
        int count=Json.GetArray(foe,"cards").Count;
        var sc=new Scenario{slots=count};
        total=1;duel=null;recent=null;
        var lows=new int[ids.Length];var spans=new int[ids.Length];
        for(int i=0;i<ids.Length;i++){
            int lo=Math.Max(1,sc.Low(ids[i])),hi=Math.Min(count,sc.High(ids[i]));
            if(lo>hi)throw new InvalidDataException("刻纹没有合法格位");
            lows[i]=lo-1;spans[i]=hi-lo+1;
            total=(int)Math.Min(1000000000L,(long)total*spans[i]);
        }

        int[] History(string prefix){
            int[] known=Enumerable.Repeat(-1,ids.Length).ToArray();
            for(int i=0;i<ids.Length;i++){
                var row=history==null?null:Json.GetObject(history,N(ids[i]));
                if(row==null)continue;
                int pos=(int)Json.GetNumber(row,prefix+"Slot",-1);
                int when=(int)Json.GetNumber(row,prefix+"Round",0);
                if(when>0 && when<Json.GetNumber(race.request,"round",0) &&
                   pos>=lows[i] && pos<lows[i]+spans[i])known[i]=pos;
            }
            return known.Any(v=>v>=0)?known:null;
        }
        duel=History("duel");recent=History("recent");
        return Placements(total,lows,spans,duel,recent);
    }
    static bool MatchSlots(int[] slots,int[] target){
        if(target==null)return false;
        for(int k=0;k<slots.Length;k++)if(target[k]>=0 && slots[k]!=target[k])return false;
        return true;
    }
    static string SideKey(Obj side)=>Json.Serialize(new {cards=side["cards"],hand=Json.GetArray(side,"handCards")??new Items()});

    // Only the free coordinates are shuffled, including when locks are non-contiguous.
    static Items MutateFree(Random rng,Items root,int[] free,Items available,bool restart){
        var row=new Items(root);
        if(restart){
            var shuffled=available.Concat(new object[]{0}).OrderBy(x=>rng.Next()).ToList();
            for(int i=0;i<free.Length;i++)row[free[i]]=i<shuffled.Count?shuffled[i]:0;
            return row;
        }
        int count=rng.Next(100)<68?1:rng.Next(2,5);
        for(int t=0;t<count;t++){
            int i=rng.Next(free.Length),j=rng.Next(free.Length),op=rng.Next(4);
            var a=row[free[i]];
            if(op==0){row[free[i]]=row[free[j]];row[free[j]]=a;}
            else if(op==1){
                int step=Math.Sign(j-i);
                for(int k=i;k!=j;k+=step)row[free[k]]=row[free[k+step]];
                row[free[j]]=a;
            }else{
                var spare=new Items(available);
                foreach(int slot in free)spare.Remove(row[slot]);
                spare.Add(0);row[free[i]]=spare[rng.Next(spare.Count)];
            }
        }
        return row;
    }

    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);
    public static object Run(string raw,Obj cmd,CancellationToken ct,Action<string> status,Action<object> partial=null){
        ct.ThrowIfCancellationRequested();
        bool fine=Json.GetBool(cmd,"search",false) && timeBeginPeriod(1)==0;
        try{return RunCore(raw,cmd,ct,status,partial);}
        finally{if(fine)timeEndPeriod(1);}
    }
    // The recorded hand belongs to the previous round. A growth card kept in
    // hand is already one level higher when the next round is being prepared.
    static int GrowHandCard(int id){
        if(id<=0)return id;
        var info=Json.GetObject(BattleCards,N(id));
        if(info==null)return id;
        if(Json.GetString(info,"ds","").IndexOf("[成长]",StringComparison.Ordinal)<0)return id;
        if((int)Json.GetNumber(info,"r",2)>=2)return id;
        int up=id+10000;
        return BattleCards.ContainsKey(N(up))?up:id;
    }
    static void GrowHistoryHand(Obj side){
        var hand=Json.GetArray(side,"handCards");
        if(hand==null)return;
        for(int i=0;i<hand.Count;i++)hand[i]=GrowHandCard(Convert.ToInt32(hand[i]));
    }
    // Level-3 herbs whose refine effect is applied at the start of the next
    // battle. The keys match the existing permanentBuffTempDatas herb ids.
    static bool Level3RefineBuff(int id,out int key,out int amount){
        key=0;amount=0;
        switch(id){
            case 9020001: key=10008;amount=5; return true;   // 归元草3：生命及上限+5
            case 9020002: key=10009;amount=5; return true;   // 金梭兰3：伤害5
            case 9020004: key=10010;amount=2; return true;   // 愈甘菊3：恢复2
            case 9020008: key=10011;amount=1; return true;   // 神力草3：加攻1
            case 9020010: key=10012;amount=2; return true;   // 飞枭灵芝3：速度+2
            case 9020012: key=10013;amount=2; return true;   // 穿肠紫蕨3：内伤2
            case 9020016: key=10014;amount=16; return true;  // 归岩草3：防+16
            case 9020021: key=10017;amount=8; return true;   // 火梭兰3：对方生命上限-8
            case 9020022: key=10018;amount=1; return true;   // 失力草3：减攻1
            case 9020023: key=10019;amount=3; return true;   // 清甘菊3：辟邪3
            case 9020024: key=10020;amount=15; return true;  // 影枭灵芝3：自损15，首次用牌后再次行动
            default: return false;
        }
    }
    static void AddPermanentBuff(Obj side,int key,int amount){
        var buffs=Json.GetObject(side,"permanentBuffs");
        if(buffs==null){buffs=new Obj();side["permanentBuffs"]=buffs;}
        string name=N(key);
        buffs[name]=(int)Json.GetNumber(buffs,name,0)+amount;
    }
    // Worst-case next-round preparation: assume every eligible level-3 herb
    // is refined before the battle. Same-name herbs stack except 影枭灵芝3,
    // whose extra-action effect is allowed at most once.
    static int ApplyWorstCaseHerbRefines(Obj side,bool shadow=false){
        var hand=Json.GetArray(side,"handCards");
        if(hand==null)return 0;
        bool shadowUsed=shadow;
        int count=0;
        for(int i=hand.Count-1;i>=0;i--){
            int id=Convert.ToInt32(hand[i]),key,amount;
            if(!Level3RefineBuff(id,out key,out amount))continue;
            if(id==9020024){
                if(shadowUsed)continue;
                shadowUsed=true;
            }
            AddPermanentBuff(side,key,amount);
            hand.RemoveAt(i);
            count++;
        }
        return count;
    }
    // Public boards only. Keep the newest example of the requested strategy.
    static int ChooseHistory(Obj packet,Obj req,int mode,out Items possible,bool latestOnly=false){
        possible=new Items();
        var all=Json.GetArray(packet,"foeBoards");
        if(all==null || Json.GetString(packet,"foeStatus","")!="matched")return 0;
        int now=(int)Json.GetNumber(req,"round",0);
        var foe=Json.GetObject(req,"foe");
        var rows=all.OfType<Obj>().Where(x=>Json.GetNumber(x,"round",0)>0 && Json.GetNumber(x,"round",0)<now)
            .OrderByDescending(x=>Json.GetNumber(x,"round",0)).ToList();
        foreach(var entry in rows){
            var source=Json.GetArray(entry,"cards");
            if(source==null || source.Count<1 || source.Count>8)continue;
            var ids=source.Select(x=>Convert.ToInt32(x)).ToList();
            // Early rounds open only part of the board. A recorded board can
            // therefore be shorter than the current one; unused new slots stay
            // empty instead of discarding the whole history record.
            int slots=Json.GetArray(foe,"cards").Count;
            if(ids.Count>slots)continue;
            if(!ids.Any(i=>i>0)||ids.Any(i=>i!=0 && !BattleCards.ContainsKey(N(i))))continue;
            int song=ids.FindIndex(Race.IsSong);
            bool dream=ids.Contains(348);
            if(!latestOnly){
                if(BattleMode.Dream(mode)){
                    if(!dream)continue;
                    // Use the exact order the opponent actually played last time;
                    // do not relocate the dream card to the 8th slot.
                }else if(BattleMode.Defense(mode)){
                    if(song<0 || dream)continue;
                    // Keep the actual order: a 困仙曲 can follow 转弦 instead of
                    // being in the first slot.
                }else if(song>=0 || dream)continue;
            }
            while(ids.Count<slots)ids.Add(0);
            var deck=ids.Cast<object>().ToList();
            foe["cards"]=deck;
            // A proxy is a set of possible holdings, including the cards on the board.
            var recordedHand=Json.GetArray(entry,"handCards");
            var source93=Json.GetString(entry,"source","unknown");
            if(recordedHand!=null && source93!="unknown"){
                var nextHand=new Items(recordedHand);
                if(source93=="proxy")foreach(int id in ids)nextHand.Remove(id);
                GrowHistoryHand(new Obj{{"handCards",nextHand}});
                foe["handCards"]=nextHand;
            }else foe.Remove("handCards");
            req["historicalDeck"]=true;
            int when=Convert.ToInt32(entry["round"]);
            return when;
        }
        return 0;
    }
    // Pick the primary reference for the selected battle mode.  Defense and
    // dream modes must use the most recent board where the opponent actually
    // played the matching card; the ordinary latest board is only a secondary
    // coverage target.  With no matching history, return 0 so the caller keeps
    // the mode-specific sandbag instead of silently falling back to last round.
    static int ChooseHistoryForMode(Obj packet,Obj req,int mode,Obj histReq,out Items possible,out Obj latestReq,out int latestRound){
        latestReq=null;latestRound=0;
        if(BattleMode.Defense(mode)||BattleMode.Dream(mode)){
            int selected=ChooseHistory(packet,histReq,mode,out possible);
            if(selected<=0)return 0;
            latestReq=Json.ParseObject(Json.Serialize(req));
            latestRound=ChooseHistory(packet,latestReq,mode,out _,true);
            if(latestRound<=0 || latestRound==selected){latestReq=null;latestRound=0;}
            return selected;
        }
        return ChooseHistory(packet,histReq,mode,out possible,true);
    }
    // Actual actions, not deck suffixes. Repeated cards on a chase share a turn.
    static string Opening(Plan p,int mode){
        string Key(Hit h){
            int n=h.playedAt.TakeWhile(t=>t<=4).Count();
            return string.Join(",",h.played.Take(n))+"@"+string.Join(",",h.playedAt.Take(n))+
                ":"+string.Join(",",h.dealt.Take(n))+"#"+string.Join(",",h.runeTurns.Where(t=>t%100<=4));
        }
        return (BattleMode.Last(mode)?"":Key(p.first))+"|"+(BattleMode.First(mode)?"":Key(p.last));
    }
    static int PeakTurn(Hit h){
        return Enumerable.Range(1,h.moves).Where(t=>h.Damage(t)>h.Damage(t-1))
            .OrderByDescending(t=>h.Damage(t)-h.Damage(t-1)).FirstOrDefault();
    }
    static string PeakPair(Plan p,int mode){
        return (BattleMode.Last(mode)?0:PeakTurn(p.pills.first))+"/"+(BattleMode.First(mode)?0:PeakTurn(p.pills.last));
    }
    // Native logs expose card use and rune events, not debuff application.
    // V88: count opposing actions, not individual plays or global half-turns.
    static byte[] OppMoves88(List<Obj> runs,int[] board){
        byte[] common=null;
        foreach(var run in runs){
            var moves=new byte[board.Length];
            int previous=-1,at=0;
            foreach(Obj step in Json.GetArray(run,"steps")){
                if(Json.GetString(step,"actor","")!="R")continue;
                int t=(int)Json.GetNumber(step,"turn",0);
                if(t!=previous){at++;previous=t;}
                int slot=(int)Json.GetNumber(step,"slot",0)-1;
                if(slot<0 || slot>=board.Length || moves[slot]!=0 || board[slot]<=0 || at>255)continue;
                if(Json.GetNumber(step,"card",-1)==board[slot])moves[slot]=(byte)at;
            }
            if(common==null)common=moves;
            else for(int j=0;j<moves.Length;j++)if(common[j]!=moves[j])common[j]=0;
        }
        return common;
    }
    static string OppTrace(Obj run,out string timing){
        var damage=new List<int>();var cards=new List<string>();var events=new List<string>();
        int previous=-1;
        foreach(Obj step in Json.GetArray(run,"steps")){
            if(Json.GetString(step,"actor","")!="R")continue;
            int turn=(int)Json.GetNumber(step,"turn",0);
            if(turn!=previous){damage.Add(0);previous=turn;}
            int at=damage.Count;
            foreach(var id in Json.GetArray(step,"runes")??new Items())events.Add("r"+id+"@"+at);
            int card=(int)Json.GetNumber(step,"card",-1);
            if(card<0)continue;
            int dealt=(int)Json.GetNumber(step,"damage",0);
            damage[at-1]+=dealt;
            if(at<=4)cards.Add(card+"@"+at+":"+dealt);
            string name=Json.GetString(step,"name","");
            if(Race.IsSong(card)||name.Contains("困仙")||name.EndsWith("•虎")||name.EndsWith("·虎"))
                events.Add("card"+card+"@"+at);
        }
        int peak=damage.DefaultIfEmpty(0).Max();
        int first=damage.FindIndex(x=>x>0)+1;
        int burst=damage.FindIndex(x=>x>0 && x*2>=peak)+1;
        timing="first="+first+",burst="+burst+",peak="+(peak>0?damage.IndexOf(peak)+1:0)+","+string.Join(",",events);
        return timing+"|"+string.Join(",",cards);
    }
    // P1 uses only public history and a fixed table of older replay transitions.
    // No forecast is added to the observed history or to the scoring weights.
    static Items Forecast85(Obj packet,Obj foe,int round){
        int level=(int)Json.GetNumber(foe,"level",1);
        int sect=(int)Json.GetNumber(foe,"sect",0),career=(int)Json.GetNumber(foe,"career",0);
        int character=(int)Json.GetNumber(foe,"characterId",0);
        int[] decks={0,2,3,5,6,8,9,11};
        int job=career>0 && career<decks.Length?decks[career]:0;
        int Family(object item){
            int id=Convert.ToInt32(item);var card=Json.GetObject(BattleCards,N(id));
            return card==null?0:id-10000*(int)Json.GetNumber(card,"r",0);
        }
        var board=Json.GetArray(foe,"cards")??new Items();
        var held=Json.GetArray(foe,"handCards")??new Items();
        var last=board.Select(Family).Where(b=>b>0).Distinct().ToList();
        var known=new HashSet<int>(last.Concat(held.Select(Family)));
        var recent=new HashSet<int>((Json.GetArray(packet,"foeBoards")??new Items()).OfType<Obj>()
            .Where(h=>Json.GetNumber(h,"round",0)<round && Json.GetNumber(h,"round",0)>=round-4)
            .SelectMany(h=>Json.GetArray(h,"cards")??new Items()).Select(Family));
        var scores=new Dictionary<int,double>();
        void Vote(string feature,double weight){
            if(!Prior85.Data.TryGetValue(N(level)+feature,out int[] hits))return;
            for(int t=0;t<hits.Length;t+=2){
                int cid=hits[t];var c=Json.GetObject(BattleCards,N(cid));
                if(c==null || Race.IsSong(cid) || Json.GetNumber(c,"lv",1)>level)continue;
                int school=(int)Json.GetNumber(c,"se",0);
                if(school>0?school!=sect:cid/1000000!=job)continue;
                scores.TryGetValue(cid,out double cur);
                scores[cid]=cur+weight*hits[t+1];
            }
        }
        Vote("s"+N(sect),.15);Vote("h"+N(character),.25);
        if(job>0)Vote("c"+N(career),.15);
        foreach(int id in last)Vote("b"+N(id),.45/last.Count);
        var ordered=scores.Keys.OrderByDescending(k=>scores[k]*(recent.Contains(k)&&!known.Contains(k)?1.5:1)).ThenBy(k=>k).ToList();
        var fresh=ordered.Where(k=>!known.Contains(k)).Take(4).ToList();
        int returning=ordered.FirstOrDefault(k=>recent.Contains(k)&&!known.Contains(k));
        if(returning>0 && !fresh.Contains(returning))fresh.Add(returning);
        // One extra copy is useful for a repeated play or a native upgrade.
        int duplicate=ordered.FirstOrDefault(k=>board.Any(v=>Convert.ToInt32(v)==k) && !held.Any(v=>Convert.ToInt32(v)==k));
        if(duplicate>0)fresh.Add(duplicate);
        return fresh.Cast<object>().ToList();
    }
    // Rotate guesses between reverse searches. Never grant the whole list at once.
    static Items Window85(Items guesses,int index){
        if(guesses.Count<=3)return guesses;
        int n=guesses.Count-1;
        return new Items{guesses[(index*2)%n],guesses[(index*2+1)%n],guesses[n]};
    }
    static List<Obj> Counters(Race race,Plan root,Items possible,Dictionary<int,double> likelihood,int sample94,CancellationToken ct,Action tick,Func<long> left,out int synthesized,out int handRows,Action<int> counted,Action<object> observe){
        synthesized=0;
        handRows=0;
        var source=Json.ParseObject(race.PredictCheck(root,false,null));
        var opp=Json.GetObject(source,"foe");
        var deck=Json.GetArray(opp,"cards");
        var knownHand=(Json.GetArray(opp,"handCards")??new Items()).Where(x=>Convert.ToInt32(x)>0).ToList();
        if(likelihood.Count>0)knownHand.RemoveAll(v=>{
            int id=Convert.ToInt32(v);
            return likelihood.TryGetValue(id,out double weight) && !Hand93.Include(id,sample94,weight);
        });
        var result=new List<Obj>();
        var seen=new HashSet<string>{SideKey(opp)};
        int mode=race.mode,hold=BattleMode.Defense(mode)?1:0;
        void Add(Items row,Items hand,string label){

            var side=new Obj(opp);side["cards"]=row;side["handCards"]=hand;
            if(seen.Add(SideKey(side)))result.Add(new Obj{{"side",side},{"label",label}});
        }
        // No independent "move a defense card earlier" heuristic.  The old
        // heuristic is deliberately dropped; any defensive early cards now
        // have to come from the DLL's own counter search (or game history).
        foreach(bool extend in new[]{false,true}){
            long remaining=left();
            if(remaining<180 || (extend && possible.Count==0))continue;
            var pool=deck.Where(x=>Convert.ToInt32(x)>0).ToList();
            pool.AddRange(knownHand);
            if(extend)pool.AddRange(possible);
            var mine=new Obj(opp);mine["initial"]=deck;mine["cards"]=pool;mine["handCards"]=new Items();
            var q=new Obj(source);q["me"]=mine;q["foe"]=source["me"];
            q["slots"]=deck.Count;q["first"]=BattleMode.NativeOrder(mode,true);
            q["searchMode"]="rank";q["threads"]=4;
            q["timeLimitMs"]=(int)Math.Max(60,Math.Min(300,remaining-40));q["earlyKill"]=true;
            q["topN"]=24;q["maxConsumeSustain"]=Race.Owned(opp,2015)?3:2;
            // Counters is also a normal solve for the opponent.  Let the
            // native solver try the same synthesis/upgrade routes the canju
            // UI allows, instead of only permuting the cards already present.
            q["allowRefine"]=true;
            var raw=Job(true,Json.Serialize(q),ct,tick);
            int begin=result.Count;
            foreach(Obj item in Json.GetArray(raw,"best")??new Items()){
                var row=Json.GetArray(item,"cards");
                if(row==null || row.Count!=deck.Count)continue;
                if(hold==1 && !row.Any(x=>Race.IsSong(Convert.ToInt32(x))))continue;
                if(BattleMode.Dream(mode) && !row.Contains(348))continue;
                // A synthesized row contains upgraded card ids that are not
                // in the input pool.  The solver already returned the
                // remaining hand after that synthesis, so prefer it instead
                // of subtracting from the pre-synthesis pool.
                var handAfter=Json.GetArray(item,"remainingHand");
                if(handAfter!=null)handRows++;
                var hand=handAfter==null?new Items(pool):handAfter;
                if(handAfter==null && row.Any(x=>Convert.ToInt32(x)>0 && !hand.Remove(x)))continue;
                if(handAfter!=null){
                    var plain=new Items(pool);
                    if(row.Any(x=>Convert.ToInt32(x)>0 && !plain.Remove(x)))synthesized++;
                }
                if(extend){
                    // Strip unused guesses from the remaining hand. An extra copy
                    // counts only when consumed, including a native synthesis.
                    bool used85=false;
                    hand=new Items(hand);
                    foreach(var guess in possible){
                        int spare=hand.Count(x=>Equals(x,guess));
                        int original=knownHand.Count(x=>Equals(x,guess))+deck.Count(x=>Equals(x,guess));
                        if(spare>0)hand.Remove(guess);
                        else if(original==0 || row.Count(x=>Equals(x,guess))>original ||
                            row.Any(x=>Convert.ToInt32(x)==Convert.ToInt32(guess)+10000 &&
                               row.Count(y=>Equals(x,y))>deck.Concat(knownHand).Count(y=>Equals(x,y))))used85=true;
                    }
                    if(!used85)continue;
                }

                Add(row,hand,extend?"推测牌池":BattleMode.Song(mode)?"针对困仙":"对手拆招");
            }
            // Rank only native replies. Keep the first native answer and spread
            // the remaining budget across distinct observed opposing openings.
            int cap=extend?2:6;
            var replies=result.Skip(begin).ToList();
            if(replies.Count==0)continue;
            var risk=new Dictionary<Obj,int>();
            var path=new Dictionary<Obj,string>();
            var timing=new Dictionary<Obj,string>();
            var delays=new Dictionary<Obj,int>();
            foreach(var reply in replies){
                risk[reply]=0;
                path[reply]=string.Join(",",Json.GetArray((Obj)reply["side"],"cards").Take(4));
            }
            for(int at=0;at<replies.Count && left()>45;at+=8){
                ct.ThrowIfCancellationRequested();
                var chunk=replies.Skip(at).Take(8).ToArray();
                var batch=chunk.Select(o=>new Obj(source){["foe"]=o["side"]}).ToArray();
                var rows=Json.GetArray(Call(predict_batch,Json.Serialize(batch)),"results");
                counted(chunk.Length);
                if(rows==null || rows.Count!=chunk.Length)break;
                for(int j=0;j<chunk.Length;j++){
                    var row=(Obj)rows[j];
                    var hit=Plan.Read(row,root.cards);hit.mode=mode;
                    int Risk(Hit h)=>h.won?h.moves:100-h.moves;
                    risk[chunk[j]]=BattleMode.First(mode)?Risk(hit.first):BattleMode.Last(mode)?Risk(hit.last):Math.Max(Risk(hit.first),Risk(hit.last));
                    var runs=Json.GetArray(row,"runs").Cast<Obj>().Where(r=>
                        Json.GetBool(r,"meFirst",false)?!BattleMode.Last(mode):!BattleMode.First(mode));
                    var signatures=new List<string>();var times=new List<string>();
                    foreach(var run in runs){
                        signatures.Add(OppTrace(run,out string timeKey));
                        times.Add(timeKey);
                    }
                    path[chunk[j]]=string.Join(";",signatures);
                    timing[chunk[j]]=string.Join(";",times);
                    if(root.Both(10) && hit.Both(10))delays[chunk[j]]=hit.Deadline()-root.Deadline();
                }
                tick();
            }
            var ranked=replies.OrderByDescending(o=>risk[o]).ToList();
            var paths=new HashSet<string>();var windows=new HashSet<string>();
            var keep=new List<Obj>();
            void Admit(Obj o,bool newWindow){
                if(keep.Count>=cap || paths.Contains(path[o]))return;
                if(newWindow && (!timing.ContainsKey(o)||windows.Contains(timing[o])))return;
                if(timing.ContainsKey(o))windows.Add(timing[o]);
                paths.Add(path[o]);keep.Add(o);
            }
            Admit(replies[0],false);
            Admit(ranked[0],false);
            foreach(var o in ranked)Admit(o,true);
            foreach(var o in ranked)Admit(o,false);
            if(observe!=null)foreach(var o in replies)observe(new {
                extend,forecast85=extend?possible:null,cards=((Obj)o["side"])["cards"],kept=keep.Contains(o),measured=timing.ContainsKey(o),
                signature=path[o],risk=risk[o],delay=delays.TryGetValue(o,out int d)?(int?)d:null
            });
            result.RemoveRange(begin,replies.Count);
            result.AddRange(keep);
        }
        return result;
    }
    // Historical target only. Never put its cards into the current candidate pool.
    static Plan Previous92(Obj cmd,Obj packet,int round,int width,int mode){
        var previous=Json.GetObject(cmd,"previousBoard92")??Json.GetObject(packet,"previousBoard92");
        if(previous==null||round<2||Json.GetNumber(previous,"round",0)!=round-1)return null;
        var row=Json.GetArray(previous,"cards");
        if(row==null||row.Count==0||row.Count>8)return null;
        bool Valid(object x)=>x is int i&&i>=0&&(i==0||BattleCards.ContainsKey(N(i)));
        if(!row.All(Valid)||!row.Any(x=>(int)x>0)||row.Skip(width).Any(x=>(int)x!=0))return null;
        var cards=row.Take(width).ToList();while(cards.Count<width)cards.Add(0);
        var hand=Json.GetArray(previous,"handCards")??new Items();
        return new Plan{cards=cards,mode=mode,valid=false,handAfter=hand.Where(x=>Valid(x)&&(int)x>0).ToList()};
    }
    static object RunCore(string raw,Obj cmd,CancellationToken ct,Action<string> status,Action<object> partial){
        var packet=Json.ParseObject(raw);
        var req=Json.ParseObject((string)packet["request"]);
        var me=(Obj)req["me"];var foe=(Obj)req["foe"];
        int mode=Convert.ToInt32(cmd["mode"]);
        // V83. Only use completed round N-1. Ties and missing data keep both orders.
        if(mode>=0 && mode<4 && packet.ContainsKey("previousMeExp") && packet.ContainsKey("previousFoeExp")){
            double left=Json.GetNumber(packet,"previousMeExp",-1),right=Json.GetNumber(packet,"previousFoeExp",-1);
            if(left>=0 && right>=0 && left!=right)mode+=left>right?4:8;
        }
        if(BattleMode.Dream(mode) && (Json.GetString(packet,"foeStatus","")!="matched" ||
            !Json.GetBool(Json.GetObject(Json.GetObject(packet,"effects")??new Obj(),"foe")??new Obj(),"known",false) ||
            !Race.Owned(foe,3007)))throw new Exception("未确认对方持有梦·天音困仙曲");
        bool search=Json.GetBool(cmd,"search",false);
        int hp=Convert.ToInt32(Json.GetNumber(packet,"hp",115)+Json.GetNumber(cmd,"offset",0));
        if(hp<1 || hp>3000 || mode<0 || mode>=BattleMode.Count)throw new Exception("检查血量与模式");
        foe["hp"]=hp-Scenario.Base(Convert.ToInt32(foe["level"]));
        var values=Json.GetObject(cmd,"values");
        if(values!=null){
            ApplyValues(me,Json.GetObject(values,"me"));
            ApplyValues(foe,Json.GetObject(values,"foe"));
        }
        int[] ArrayOf(string k)=>((Items)cmd[k]).Select(x=>Convert.ToInt32(x)).ToArray();
        // Never let history replace the sandbox.  Keep a deep copy for the
        // public-history coverage pass and leave `req` as the sandbag target.
        var histReq=Json.ParseObject(Json.Serialize(req));
        // 原序/拆招默认使用最近一轮的完整快照；防困/梦困的主参考必须是
        // 对手最近一次实际使用对应困仙牌的那一轮。无匹配历史时按模式
        // 对应沙包处理，不能偷偷退回最近一轮。
        // 若最近一轮与匹配轮不同，只把它放进额外覆盖组，供综合推荐和
        // 强敌预案防变招，不再冒充历史原序。
        int window93=Math.Max(1,Math.Min(99,(int)Json.GetNumber(cmd,"handWindow93",Json.GetNumber(packet,"handWindow93",3))));
        Hand93.Estimate(Json.GetArray(packet,"foeBoards"),window93);
        int historyRound=ChooseHistoryForMode(packet,req,mode,histReq,out var possible,out var latestReq,out var latestRound);
        bool sandbagOnly=Json.GetString(cmd,"battleKind","game")=="sandbag";
        if(sandbagOnly){historyRound=0;latestReq=null;possible=new Items();}
        int roundNo=Convert.ToInt32(Json.GetNumber(req,"round",0));
        var hand93=new Obj{{"round",roundNo-1},{"source","unknown"}};
        var records93=Json.GetArray(packet,"foeBoards")??new Items();
        var snapshot93=new Items(records93){hand93};
        Hand93.Estimate(snapshot93,window93);
        var likelihood94=new Dictionary<int,double>();
        var selected94=records93.OfType<Obj>().FirstOrDefault(x=>Json.GetNumber(x,"round",0)==historyRound);
        if(selected94!=null && Json.GetString(selected94,"source","")=="proxy"){
            var weights94=Json.GetObject(selected94,"handWeights")??new Obj();
            foreach(var kv in weights94){
                int id=Convert.ToInt32(GrowHandCard(Convert.ToInt32(kv.Key)));
                likelihood94[id]=Math.Max(likelihood94.TryGetValue(id,out double old94)?old94:0,Convert.ToDouble(kv.Value));
            }
        }
        int sample94=0;
        AddXianMoGrantedCards(foe,roundNo);
        AddXianMoGrantedCards((Obj)histReq["foe"],roundNo);
        AddDaoTuCards(foe,roundNo);
        AddDaoTuCards((Obj)histReq["foe"],roundNo);
        AddDreamUpgradeCards(foe,roundNo);
        AddDreamUpgradeCards((Obj)histReq["foe"],roundNo);
        ApplyXianMoVirtualLastSlot(foe,roundNo);
        ApplyXianMoVirtualLastSlot((Obj)histReq["foe"],roundNo);
        if(latestReq!=null){
            var latestFoe=(Obj)latestReq["foe"];
            AddXianMoGrantedCards(latestFoe,roundNo);
            AddDaoTuCards(latestFoe,roundNo);
            AddDreamUpgradeCards(latestFoe,roundNo);
            ApplyXianMoVirtualLastSlot(latestFoe,roundNo);
        }
        int herbRefines=0;
        if(historyRound>0)herbRefines+=ApplyWorstCaseHerbRefines((Obj)histReq["foe"]);
        if(latestReq!=null)herbRefines+=ApplyWorstCaseHerbRefines((Obj)latestReq["foe"]);
        var guesses85=search && historyRound>0?Forecast85(packet,(Obj)histReq["foe"],roundNo):new Items();

        if(!search){
            var one=new Race(Json.Serialize(req),mode,null,null);
            if(!one.Ready())throw new Exception("困仙模式需要首动打出天音困仙曲");
            var p=Plan.Read(Job(false,one.Predict(),ct),one.board);
            if(BattleMode.Song(mode) && !one.CheckRules(p,p))throw new Exception("首动未打出天音困仙曲");
            return new {current=true,first=HitData(p.first,10),last=HitData(p.last,10)};
        }
        var turns=new Dictionary<int,int>();
        var runeRules=Json.GetObject(cmd,"runeTurns")??new Obj();
        foreach(var item in runeRules)turns[int.Parse(item.Key)]=Convert.ToInt32(item.Value);
        bool scoreTiPo=Json.GetBool(cmd,"scoreTiPo",false);
        int[] rules=ArrayOf("rules"),moves=ArrayOf("moves");
        var stats91=Json.GetObject(me,"permanentBuffs")??new Obj();
        int init91=(int)Json.GetNumber(stats91,"10023",0),cap91=(int)Json.GetNumber(stats91,"10024",int.MaxValue);
        scoreTiPo=scoreTiPo&&cap91>init91;
        int Gain91(Plan x,int h=10)=>x.Effective(h,init91,cap91);
        var game91=new Dictionary<Plan,double>();
        var invalid91=new HashSet<Plan>();
        bool mandatory91=rules!=null&&rules.Any(n=>n==-1||n>100);

        // Search budget.  The budget is wall time for candidate generation and
        // verification.  It may be overridden by a driver/test (budgetMs) but
        // the production UI never sends that field: default is 30 s, with the
        // first verified plan shown immediately and one update at 3 s if still running.
        long budgetMs=(long)Json.GetNumber(cmd,"budgetMs",30000);
        if(budgetMs<200)budgetMs=200;
        long partialAt=(long)Json.GetNumber(cmd,"partialMs",3000);
        if(partialAt<=0 || partialAt>=budgetMs)partialAt=budgetMs/2;
        var clock=Stopwatch.StartNew();
        // 持有牌数决定加时轮要保留多少候选：牌越多，牌池的组合越大，
        // 就留越宽的原版 topN 让它多评估、也多给我们一些可验算的候选。
        int held=0;
        var heldBoard=Json.GetArray(me,"cards");
        if(heldBoard!=null)for(int i=0;i<heldBoard.Count;i++)if(Convert.ToInt32(heldBoard[i])>0)held++;
        var heldHand=Json.GetArray(me,"handCards");
        if(heldHand!=null)for(int i=0;i<heldHand.Count;i++)if(Convert.ToInt32(heldHand[i])>0)held++;
        int extraTopN=Math.Min(600,Math.Max(60,held*20));
        int extraThreads=Math.Min(8,Math.Max(4,Environment.ProcessorCount-2));
        int baseSeed=Convert.ToInt32(Json.GetNumber(req,"seed",1));

        // Retain verified plans without keeping their Race batches alive.
        var pool=new List<Plan>();
        var poolKeys=new Dictionary<string,Plan>();
        var best=new Plan[3];
        Plan[] sandbagBest=null;int sandbagFastest=11;
        int fastest=11,checks=0,failedBatches=0;
        bool training=false,firstSent=false,partialSent=false,provedExhaustive=false,resumed=false,historyStageDone=false;
        var gridIds=(Json.GetArray(foe,"xianMoStrategies")??new Items()).Select(x=>Convert.ToInt32(x))
            .Where(id=>IsGrid(id)).Distinct().OrderBy(id=>id==13008?0:1).ToArray();
        var history=Json.GetObject(packet,"runeHistory");
        if(history==null && Json.GetObject(packet,"shieldHistory") is Obj oldShield)
            history=new Obj{{"13008",oldShield}};
        int reviewed=0,historyRounds=0,historySeeds=0,warmChecks=0,replySearches=0,counterSynth=0,counterHandRows=0;
        // Quality-first: keep the proven multi-round native schedule (each round
        // uses a new seed and accumulates TopN). A single long constrained call
        // with continuous restarts lost too many valid candidates on 12 real
        // late-game recordings. The DLL still owns fixed-slot enumeration and
        // action-aware search; only the outer short-call scheduling is retained.
        // With usable history: 5s seed search, 3s counters, 2s singles, 4s pairs,
        // 2s replies, 5s continue search, then 9s final review.
        long searchUntil=historyRound>0?budgetMs*5/30:budgetMs;
        long reverseUntil=budgetMs*8/30,singleUntil=budgetMs*10/30,counterUntil=budgetMs*14/30,reviewUntil=budgetMs*16/30;
        Plan primary=null,alternate=null,originalBest=null,masterBest=null;
        double masterCoverage=0;
        bool coverage82Applied=false; Action fillCoverage=null;
        object coverage82=null;var collect90=new Stopwatch();var explain90=new Stopwatch();bool tagError90=false;
        bool SameBoard82(Plan a,Plan b){
            if(!a.cards.SequenceEqual(b.cards))return false;
            var x=a.slots??new Obj();var y=b.slots??new Obj();
            return x.Count==y.Count && x.All(k=>y.ContainsKey(k.Key) && Convert.ToString(k.Value)==Convert.ToString(y[k.Key]));
        }
        var stages=new Dictionary<string,int>();
        var trace=new Dictionary<Plan,string>();
        var variants=new List<Plan>();
        var weights=new[]{35,25,25,15};
        int batchCalls=0,cacheHits=0,secondCounters=0;
        void CountProbe(int count){
            batchCalls++;
            stages.TryGetValue("counterProbes",out int prev);
            stages["counterProbes"]=prev+count;
        }
        bool audit=Json.GetBool(cmd,"auditChoices",false);
        object selectionAudit=null;
        var scenarioLog=new List<object>();
        var upgrades84=new List<object>();
        var actualTraces=new Dictionary<Plan,string>();
        var retainedTraces=new HashSet<string>();
        var probes=new List<object>();var targets=new List<object>();
        var phaseMs=new Dictionary<string,long>();long mark=0;
        void Mark(string name){
            long now=clock.ElapsedMilliseconds;
            phaseMs.TryGetValue(name,out long t);
            phaseMs[name]=t+now-mark;mark=now;
        }
        Action<object> Observe(string phase,int index){
            if(!audit)return null;
            return o=>probes.Add(new {phase,index,probe=o});
        }
        var laneLog=new Dictionary<Plan,string>();string alternateReason=null;string[] alternateTags=null;
        int[] sampleCounts=new int[4];
        var historyInfo=new Dictionary<Plan,Obj>();
        Action labelReview=null;
        var hints=new Dictionary<Plan,List<string>>();
        var orderTags=new Dictionary<Plan,string>();
        var controlNames=new Dictionary<int,string>();
        string ControlName(int id){
            if(!controlNames.TryGetValue(id,out var n)){
                var info=Json.GetObject(BattleCards,N(id));
                n=Tags90.Disrupts(info)?Json.GetString(info,"n",""):null;
                controlNames[id]=n;
            }
            return n;
        }

        Plan previous92=null;var replies92=new List<Obj>();var historical92=new HashSet<Obj>();var fixedShares=new double[]{15,20,20,10,15,10,10};double[] appliedShares=null;int[] fixedCounts=null;
        var histAltSides=new Dictionary<Plan,List<Obj>>();
        string counterError=null;
        // Eligible for a cutoff-damage tier: a predicted plan that survived the
        // DLL 大还丹 test.  Killing is tracked separately by Both(h).

        int round=0;
        long nativeEvaluated=0;

        string current=Json.Serialize(req);
        var anchor=new Race(current,mode,rules,moves);
        anchor.Options(scoreTiPo,turns);
        bool Eligible(Plan p,int tier,int h)=>p.EligibleAt(h,tier==0 && fastest<=10)&&anchor.RequiredPlayed(p,h)&&anchor.RequiredPlayed(p.pills,h);
        bool Better91(Plan a,Plan b,int h){
            if(b==null)return true;
            if(scoreTiPo){
                if(a.Both(h)!=b.Both(h))return a.Both(h);
                if(a.Both(h)&&Gain91(a,h)!=Gain91(b,h))return Gain91(a,h)>Gain91(b,h);
            }
            if(a.pills.Floor(h)==b.pills.Floor(h)&&a.Floor(h)==b.Floor(h)&&a.Both(h)==b.Both(h)&&a.Holes()!=b.Holes())return a.Holes()<b.Holes();
            return a.BetterAt(b,h,false);
        }
        var free=Enumerable.Range(0,anchor.board.Count).Where(i=>anchor.FixedAt(i)==0).ToArray();
        // Fixed-slot enumeration and action constraints now run inside the DLL.
        // Keep the old walker dormant until the native implementation is verified.
        bool locked=LegacyOuterFixedSearch && free.Length!=anchor.board.Count;
        // Locked search already visits each layout once. Across native search
        // rounds, memoize only deterministic hits for an identical predict input.
        var hits=locked?null:new Dictionary<string,Tuple<Hit,Hit>>(StringComparer.Ordinal);
        int reusedChecks=0;
        long memoChars=0;
        int refined=0,nativeSeeds=0;
        bool layoutComplete=false;
        object makeView(bool partialView,Plan preview=null,bool? sandbagView=null){
            bool sb=sandbagView??sandbagOnly;
            var viewBest=sb && sandbagBest!=null?sandbagBest:best;
            int viewFastest=sb && sandbagBest!=null?sandbagFastest:fastest;
            bool fallback=preview==null && viewFastest>10 && viewBest[0]!=null;
            int start=preview!=null?preview.Deadline():(viewFastest<=10?viewFastest:10);
            var plans=new Items();

            var picks=sb?new[]{viewBest[0],viewBest[1],viewBest[2],(Plan)null,(Plan)null}:new[]{primary,alternate,originalBest,masterBest,preview??viewBest[0]};
            for(int i=0;i<picks.Length;i++){
                var p=picks[i];if(p==null||(!sb&&invalid91.Contains(p)))continue;
                if(i>=3 && !sb){
                    bool duplicate=false;
                    for(int k=0;k<i;k++)if(picks[k]!=null && (i==3 && coverage82Applied?SameBoard82(picks[k],p):picks[k].cards.SequenceEqual(p.cards))){duplicate=true;break;}
                    if(duplicate)continue;
                }
                // Sandbag tiers are evaluated at their cutoff (fastest, +1, +2),
                // not at the selected plan's own kill turn. The old UI showed
                // this cutoff explicitly as 4动/5动 even when the plan could kill earlier.
                int h=sb?(viewFastest<=10?Math.Min(10,viewFastest+i):10):(p.Both(10)?p.Deadline():10);
                historyInfo.TryGetValue(p,out var histInfo);
                if(!anchor.RequiredPlayed(p,h)||!anchor.RequiredPlayed(p.pills,h))continue;
                bool estimated91=!sb&&i!=4&&game91.ContainsKey(p);
                double gain91=estimated91?game91[p]:Gain91(p,h);
                var notes=new List<string>();
                if(!sb && !partialView){
                    if(i==2 && orderTags.TryGetValue(p,out string orderText))notes.Add(orderText);
                    if(i==1 && alternateTags!=null)notes.AddRange(alternateTags);
                    if(hints.TryGetValue(p,out var checkedNotes))notes.AddRange(checkedNotes);
                    if(notes.Count==0 && histInfo==null)notes.Add("暂无对战验算");
                }else if(sb && !partialView && p.Both(h))notes.Add("沙包第 "+p.Deadline()+" 动斩杀");
                plans.Add(new {i,h,hFallback=fallback,p.cards,history=histInfo,runeSlots=p.slots,trained=scoreTiPo && gain91>0,tiPoGain=gain91,estimated91,
                    synthesized=p.synthesized,
                    tacticTags=notes.Where(x=>!String.IsNullOrWhiteSpace(x)).Distinct().Take(3).ToArray(),reason=i==1?alternateReason:null,
                    sameAsPrimary=i==2 && primary!=null && p.cards.SequenceEqual(primary.cards),
                    lethal=p.Both(h),kill=p.Deadline(),damage=p.pills.Floor(h),cut=p.pills.Short(h),
                    random=p.Random()||p.pills.Random(),
                    first=HitData(p.pills.first,h),last=HitData(p.pills.last,h)});
            }
            object embeddedSandbag=null;
            if(!sb && !partialView && sandbagBest!=null)embeddedSandbag=makeView(false,null,true);
            return new {plans,fixedShares,appliedShares,fixedCounts,hand93,handWindow93=window93,handHistory93=Json.GetArray(packet,"foeBoards"),tags90=new {captureMs=collect90.Elapsed.TotalMilliseconds,describeMs=explain90.Elapsed.TotalMilliseconds,tagError90},coverage82,selectionAudit,diagnostics=audit && !partialView && !sb?new {phaseMs,targets,probes,upgrades84,guesses85}:null,scenarioLog=audit && !partialView?scenarioLog:null,stages,weights=appliedShares==null?weights:new[]{appliedShares[0],appliedShares[4]+appliedShares[5],appliedShares[1]+appliedShares[2]+appliedShares[3],appliedShares[6]}.Select(v=>(int)Math.Round(v*100)).ToArray(),batchCalls,cacheHits,secondCounters,
                elimination=audit && !partialView && !sb?pool.Concat(variants).Select(p=>new {p.cards,runeSlots=p.slots,p.synthesized,p.handAfter,lane=laneLog.TryGetValue(p,out string lane)?lane:null,stage=trace.TryGetValue(p,out string stage)?stage:"pool",gain=Gain91(p)}).ToArray():null,origin=historyRound,counterError,reviewed,historyRounds,historySeeds,warmChecks,replySearches,possibleCount=guesses85.Count,counterSynth,counterHandRows,herbRefines,synthCount=pool.Count(p=>p.synthesized),count=preview==null?pool.Count:1,fastest=start,noKill=fallback,sampleCounts,failedBatches,checks,reusedChecks,training,sandbagOnly=sb,sandbag=embeddedSandbag,masterCoverage,
                elapsedMs=clock.ElapsedMilliseconds,budgetMs,partial=partialView,
                exhaustive=provedExhaustive,layoutComplete,refined,nativeSeeds,locked,freeSlots=free.Length,rounds=round,nativeEvaluated,held,extraTopN};
        }
        Action recompute=()=>{
            int f=11;
            for(int e=0;e<pool.Count;e++){
                var q=pool[e];
                if(!q.Both(10))continue;
                int d=q.Deadline();
                if(d<f)f=d;
            }
            fastest=f;
            for(int i=0;i<3;i++)best[i]=null;
            if(f<=10){
                for(int i=0;i<3;i++){
                    int h=f+i;if(h>10)continue;
                    for(int e=0;e<pool.Count;e++){
                        var p=pool[e];
                        if(!Eligible(p,i,h))continue;
                        var prior=best[i];
                        if(Better91(p,prior,h))best[i]=p;
                    }
                }
            }else{
                // No kill within 10: one explicit '10-move highest verified damage' pick.
                for(int e=0;e<pool.Count;e++){
                    var p=pool[e];
                    if(Eligible(p,0,10) && Better91(p,best[0],10))best[0]=p;
                }
            }
        };
        Action<Race> harvest=r=>{
            checks+=r.checks;
            failedBatches+=r.failures;
            training=training||r.train;
            foreach(var p in r.baseline){
                if(p==null || p.pills==null)continue;
                if(!p.valid || !p.pills.valid)continue;
                // Keep both lethal plans and below-lethal damage plans.  Only
                // the displayed tier decides whether a plan kills by h.
                string key=string.Join(",",p.cards);
                if(poolKeys.TryGetValue(key,out var prior)){
                    if(scoreTiPo)prior.trainingRank=-Gain91(prior);
                    continue;
                }
                if(scoreTiPo)p.trainingRank=-Gain91(p);
                poolKeys.Add(key,p);
                pool.Add(p);
            }
            recompute();
        };
        Action maybePartial=()=>{
            if(partial==null || partialSent || best[0]==null)return;
            bool due=clock.ElapsedMilliseconds>=partialAt;
            if(firstSent && !due)return;
            firstSent=true;
            partialSent=due;
            partial(makeView(true));
        };
        // Preview a fully verified pair without inserting it into the ranking pool.
        void VerifyNext(Race race){
            ct.ThrowIfCancellationRequested();
            int index=race.at,stage=race.stage;
            string input=race.Predict();
            if(hits!=null && hits.TryGetValue(input,out var pair)){
                // Never reuse the old plan's rank, rune placement or validity.
                race.RecordPlan(new Plan{cards=race.candidates[index],first=pair.Item1,last=pair.Item2});
                reusedChecks++;
                maybePartial();
            }else{
                var plan=Plan.Read(Job(false,input,ct,maybePartial),race.candidates[index]);
                if(hits!=null && hits.Count<2048 && memoChars+input.Length<=4000000 &&
                    !plan.first.random && !plan.last.random){
                    hits.Add(input,Tuple.Create(plan.first,plan.last));
                    memoChars+=input.Length;
                }
                race.RecordPlan(plan);
            }
            if(firstSent || partial==null || (race.historical?race.baseline.Count<=index:stage!=1))return;
            var p=race.baseline[index];
            if(!p.Both(10) || p.pills==null || !p.pills.valid)return;
            firstSent=true;
            partialSent=clock.ElapsedMilliseconds>=partialAt;
            partial(makeView(true,p));
        }

        // Recheck a small set with the current opponent, mode and constraints.
        // Retain the verified preview until native ranking supplies more candidates.
        var warm=Json.GetArray(cmd,"warm");
        var seeds=new List<Items>();
        if(warm!=null && warm.Count>0){
            var probe=new Race(Json.Serialize(req),mode,rules,moves);
            probe.Options(scoreTiPo,turns);
            probe.candidates.Clear();
            foreach(var item in warm.Take(18))probe.Reuse(item as Items);
            while(probe.at<probe.candidates.Count && clock.ElapsedMilliseconds<Math.Min(950,searchUntil))
                probe.Record(Job(false,probe.Predict(),ct));
            warmChecks=probe.checks;
            if(probe.at==probe.candidates.Count && probe.checks>0){
                harvest(probe);
                seeds.AddRange(pool.OrderBy(t=>t.Deadline()).Select(t=>t.cards));
                maybePartial();

            }
        }
        // Keep the best DLL ranks from every seed. Each pass starts at batch 0.
        if(historyRound>0 && clock.ElapsedMilliseconds+900<searchUntil){
            long until=clock.ElapsedMilliseconds+Math.Min(1500L,(searchUntil-clock.ElapsedMilliseconds)/5);
            var passes=new List<List<Items>>();
            try{
                while(clock.ElapsedMilliseconds+80<until && historyRounds<5){
                    var hs=new Race(Json.Serialize(histReq),mode,rules,moves);
                    hs.Options(false,turns);
                    var sq=Json.ParseObject(hs.Solve());
                    long remain=until-clock.ElapsedMilliseconds;if(remain<80)break;
                    sq["timeLimitMs"]=(int)Math.Min(320,remain);
                    sq["topN"]=24;sq["threads"]=4;sq["seed"]=baseSeed+700+historyRounds;
                    var reply=Job(true,Json.Serialize(sq),ct,maybePartial);
                    hs.candidates.Clear();
                    foreach(Obj row in Json.GetArray(reply,"best")??new Items())hs.Reuse(Json.GetArray(row,"cards"));
                    passes.Add(hs.candidates);historyRounds++;
                }
            }catch(OperationCanceledException){throw;}
            catch(Exception ex){counterError=ex.Message;}
            var seen=new HashSet<string>(seeds.Select(x=>string.Join(",",x)));
            for(int rank=0;rank<24 && historySeeds<36;rank++)foreach(var pass in passes){
                if(rank>=pass.Count || !seen.Add(string.Join(",",pass[rank])))continue;
                seeds.Add(pass[rank]);if(++historySeeds>=36)break;
            }
        }
        if(locked){
            var template=anchor.candidates[0];
            var available=anchor.UnpinnedPool();
            var queue=new Queue<Items>(seeds);
            queue.Enqueue(template);
            anchor.SeedOpeners(template);
            string Id(Items row)=>string.Join(",",row);
            var ranks=new Dictionary<string,int>();
            // Enumerate distinct multiset permutations up to the small-space cap.
            // Empty slots may repeat. Real copies may only be used once.
            var layouts=new List<Items>();
            var counts=available.GroupBy(x=>Convert.ToInt32(x)).ToDictionary(g=>g.Key,g=>g.Count());
            var choices=counts.Keys.Concat(new[]{0}).ToArray();
            var scratch=new Items(template);
            void Enumerate(int depth){
                if(depth==free.Length){layouts.Add(new Items(scratch));return;}
                foreach(int id in choices){
                    if(id!=0 && counts[id]==0)continue;
                    if(id!=0)counts[id]--;
                    scratch[free[depth]]=id;
                    Enumerate(depth+1);
                    if(id!=0)counts[id]++;
                    if(layouts.Count>625)return;
                }
            }
            Enumerate(0);
            bool exact=layouts.Count<=625;
            // A complete enumeration already covers every possible seed.
            // For larger pools, start from both native rankings before mutation.
            if(free.Length>0 && (!exact || anchor.train)){
                int batches=anchor.Batches();
                for(int batch=0;batch<batches;batch++){
                    if(exact && batch==1)continue;
                    if(clock.ElapsedMilliseconds>=searchUntil)break;
                    status(batch==2?"锻体评分":"筛选候选牌序");
                    anchor.batch=batch;
                    var reply=Job(true,anchor.Solve(),ct,maybePartial);
                    nativeEvaluated+=Convert.ToInt64(Json.GetNumber(reply,"evaluated",0));
                    // Accept restores the requested slots and required cards.
                    anchor.Accept(reply);
                }
                for(int i=0;i<anchor.candidates.Count;i++){
                    var cards=anchor.candidates[i];
                    int rank=anchor.TrainingRankAt(i);
                    if(rank!=int.MaxValue)ranks[Id(cards)]=rank;
                    if(i==0 || (exact && rank==int.MaxValue))continue;
                    queue.Enqueue(cards);
                    nativeSeeds++;
                }
            }
            if(exact)foreach(var row in layouts)queue.Enqueue(row);
            var visited=new HashSet<string>();
            var historyPlans=new List<Plan>();
            var rng=new Random(baseSeed+124);
            while(clock.ElapsedMilliseconds<searchUntil){
                ct.ThrowIfCancellationRequested();
                var part=new Race(current,mode,rules,moves);
                part.Options(scoreTiPo,turns);part.candidates.Clear();
                var elite=historyPlans.OrderBy(p=>p.Both(10)?p.Deadline():11)
                    .ThenByDescending(p=>p.Both(10)?p.Floor(p.Deadline()):p.Floor(10)).Take(20).ToList();
                var near=historyPlans.OrderByDescending(p=>p.Floor(Math.Max(1,Math.Min(10,fastest)-1))).Take(10).ToList();
                int attempts=0;
                while(part.candidates.Count<24 && (queue.Count>0 || (!exact && attempts++<600))){
                    Items row;
                    if(queue.Count>0)row=queue.Dequeue();
                    else{
                        bool restart=elite.Count==0 || rng.Next(100)<9;
                        var root=template;
                        if(!restart){
                            var pick=rng.Next(4)==0?near:elite;
                            root=pick[(int)(Math.Pow(rng.NextDouble(),2.4)*pick.Count)].cards;
                        }
                        row=MutateFree(rng,root,free,available,restart);
                    }
                    int before=part.candidates.Count;
                    if(!part.Reuse(row) || before==part.candidates.Count)continue;
                    var accepted=part.candidates[before];
                    for(int i=0;i<accepted.Count;i++)
                        if(anchor.FixedAt(i)>0 && Convert.ToInt32(accepted[i])!=anchor.FixedAt(i))
                            throw new Exception("固定牌位校验失败");
                    if(!visited.Add(Id(accepted)))part.candidates.RemoveAt(before);
                }
                if(part.candidates.Count==0){layoutComplete=exact;break;}
                round++;
                status((exact?"锁位逐组验算 ":"锁位搜索 ")+round);
                while(part.at<part.candidates.Count && clock.ElapsedMilliseconds<searchUntil)
                    VerifyNext(part);
                foreach(var p in part.baseline){
                    if(!p.valid || (p.Both(10) && (p.pills==null || !p.pills.valid)))continue;
                    if(ranks.TryGetValue(Id(p.cards),out int rank))p.trainingRank=rank;
                    historyPlans.Add(p);
                }
                refined=historyPlans.Count;
                harvest(part);maybePartial();
                if(part.at<part.candidates.Count)break;
                if(exact && queue.Count==0){layoutComplete=true;break;}
            }
        }
        List<Plan> eval=null;
        var priority=new List<List<Items>>();
        var grids=new Dictionary<string,Obj>();
        int preResumeCount=0;
        Race hrace=null;
        List<Obj>[] groups=null;
        // Keep four search lanes, but give each tested board exactly one scoring class.
        var edits95=new Dictionary<Obj,int>();
        int Class95(int lane,Obj side){
            if(lane==0)return 0;
            if(lane==1)return historical92.Contains(side)?5:4;
            if(lane==3)return 6;
            return edits95[side];
        }
        Obj source=null;
        SearchOriginal:
        if(!resumed)Mark("warmAndHistory");
        while(!locked && clock.ElapsedMilliseconds<searchUntil){
            long remaining=searchUntil-clock.ElapsedMilliseconds;
            var r=new Race(Json.Serialize(req),mode,rules,moves);
            r.Options(scoreTiPo,turns);
            if(round==0 && seeds.Count>0){
                var original=r.candidates[0];
                r.candidates.Clear();
                foreach(var seed in seeds)r.Reuse(seed);
                r.Reuse(original);
            }
            r.SeedOpeners(r.candidates[0]);
            int batches=round==0?r.Batches():2;
            // Extra rounds spend at most 4 s per native solve.  The top-N is a
            // function of the number of held cards (more held cards => wider
            // candidate list and more work), not of the round number.
            // Each round also changes the local-search seed and uses more
            // walkers, so repeating a round is not a deterministic replay.
            int solveMs=round==0?0:(int)Math.Min(4000,Math.Max(100,remaining/4));
            bool stopped=false;
            for(int b=0;b<batches;b++){
                if(round>0 && clock.ElapsedMilliseconds+solveMs+75>searchUntil){
                    stopped=b==0;
                    break;
                }
                status(round==0?(b==2?"锻体评分":"正在搜索"):("加时搜索 "+round+"（"+(clock.ElapsedMilliseconds/1000)+"s / "+(budgetMs/1000)+"s）"));

                string rawSolve=r.Solve();
                if(round>0){
                    var so=Json.ParseObject(rawSolve);
                    so["timeLimitMs"]=solveMs;
                    so["topN"]=extraTopN;
                    so["threads"]=extraThreads;
                    so["seed"]=baseSeed+round;
                    rawSolve=Json.Serialize(so);
                }
                var solveReply=Job(true,rawSolve,ct,maybePartial,Math.Max(5000,solveMs+2000));
                nativeEvaluated+=Convert.ToInt64(Json.GetNumber(solveReply,"evaluated",0));
                if(Json.GetBool(solveReply,"exhaustive",false))provedExhaustive=true;
                r.Accept(solveReply);
                maybePartial();
            }
            r.FillVariants(round==0?48:16);
            // Finish both checks for small batches before the reserve starts.
            // A 600-board first pass can otherwise consume the entire window.
            if(!stopped && round>0 && r.candidates.Count>24){
                var all=r.candidates;
                for(int start=0;start<all.Count && !stopped;start+=24){
                    var part=new Race(Json.Serialize(req),mode,rules,moves);
                    part.Options(scoreTiPo,turns);
                    part.CopyBatch(r,start,Math.Min(24,all.Count-start));
                    status("加时验算 "+(start+1)+" / "+all.Count);
                    while(part.at<part.candidates.Count){
                        if(clock.ElapsedMilliseconds>=searchUntil){stopped=true;break;}
                        VerifyNext(part);
                    }
                    harvest(part);
                    maybePartial();
                }
            }else if(!stopped){
                while(r.at<r.candidates.Count){
                    if(clock.ElapsedMilliseconds>=searchUntil && (round>0 || r.best[0]!=null)){stopped=true;break;}
                    if(r.checks%10==0)status(round==0?((r.stage==0?"基准":"大还丹")+"验算 "+(r.at+1)+" / "+r.candidates.Count)
                        :("加时验算 "+(r.at+1)+" / "+r.candidates.Count+"（"+(clock.ElapsedMilliseconds/1000)+"s）"));
                    VerifyNext(r);
                    maybePartial();
                }
                harvest(r);
            }
            maybePartial();
            round++;
            if(round==1 && !stopped && clock.ElapsedMilliseconds<searchUntil){
                // Exhaustive native scoring can still return a truncated top-N.
                // Bound the number of raw layouts, including empty slots.
                var local=new Race(Json.Serialize(req),mode,rules,moves);
                local.Options(scoreTiPo,turns);
                local.candidates.Clear();
                int slots=local.board.Count;
                var ids=local.pool.Select(x=>Convert.ToInt32(x)).Distinct().ToArray();
                bool small=Math.Pow(ids.Length+1,slots)<=625;
                if(small){
                    status("逐组验算");
                    var row=new Items();
                    void Visit(){
                        if(row.Count==slots){local.Reuse(new Items(row));return;}
                        foreach(int id in ids.Concat(new[]{0})){
                            row.Add(id);Visit();row.RemoveAt(row.Count-1);
                        }
                    }
                    Visit();
                }else{
                    status("复核邻近牌序");
                    // Interleave all three deadlines so slower plans get a fair share.
                    var roots=best.Where(x=>x!=null).Select(x=>x.cards).Distinct().ToList();
                    if(roots.Count==0)roots.Add(r.candidates[0]);
                    for(int i=0;i<slots;i++){
                        for(int j=i+1;j<slots;j++)foreach(var root in roots){
                            var row=new Items(root);row[i]=root[j];row[j]=root[i];local.Reuse(row);
                        }
                        foreach(int id in ids.Concat(new[]{0}))foreach(var root in roots){
                            var row=new Items(root);row[i]=id;local.Reuse(row);
                        }
                    }
                }
                local.candidates.RemoveAll(row=>poolKeys.ContainsKey(string.Join(",",row)));
                long until=small?searchUntil:Math.Min(searchUntil,clock.ElapsedMilliseconds+Math.Min(4200,budgetMs/4));
                for(int start=0;start<local.candidates.Count;start+=12){
                    if(clock.ElapsedMilliseconds>=until)break;
                    var part=new Race(Json.Serialize(req),mode,rules,moves);
                    part.Options(scoreTiPo,turns);
                    part.candidates.Clear();
                    part.candidates.AddRange(local.candidates.Skip(start).Take(12));
                    while(part.at<part.candidates.Count && clock.ElapsedMilliseconds<until)
                        VerifyNext(part);
                    harvest(part);maybePartial();
                    if(part.at!=part.candidates.Count)break;
                    refined+=part.candidates.Count;
                }
                layoutComplete=small && refined==local.candidates.Count;
            }
            if(stopped || layoutComplete || round>100)break;
        }
        // Keep the sandbag three-tier snapshot before history candidates are
        // harvested into the shared pool. A sandbag-only run returns this view
        // directly; a game run embeds it alongside the four game tiers.
        sandbagFastest=fastest;
        sandbagBest=new Plan[3];
        if(fastest<=10){
            for(int i=0;i<3;i++){
                int h=fastest+i;if(h>10)continue;
                for(int e=0;e<pool.Count;e++){
                    var p=pool[e];
                    if(Eligible(p,i,h) && Better91(p,sandbagBest[i],h))sandbagBest[i]=p;
                }
            }
        }else{
            for(int e=0;e<pool.Count;e++){
                var p=pool[e];
                if(Eligible(p,0,10) && Better91(p,sandbagBest[0],10))sandbagBest[0]=p;
            }
        }
        if(historyRound>0 && best[0]!=null && clock.ElapsedMilliseconds<budgetMs){
            if(!historyStageDone){
                historyStageDone=true;
            hrace=new Race(Json.Serialize(histReq),mode,rules,moves);
            hrace.Options(scoreTiPo,turns);
            // Freeze targets. harvest() may replace any of the three sandbox winners.
            Mark("mainSearch");
            var roots=new List<Plan>();var roles=new List<string>();var usedRoots=new HashSet<string>();
            void Target(Plan p,string role){
                if(p==null || !usedRoots.Add(Opening(p,mode)))return;
                roots.Add(p);roles.Add(role);
            }
            var raceLeader=best[0];
            Target(raceLeader,"race");
            int n0=Math.Min(10,fastest);
            int Sustain(Plan p){
                int end=Math.Min(10,n0+2);
                if(p.pills.Short(end))return -1;
                int Delta(Hit h)=>h.Damage(end)-h.Damage(n0);
                return BattleMode.First(mode)?Delta(p.pills.first):BattleMode.Last(mode)?Delta(p.pills.last):
                    Math.Min(Delta(p.pills.first),Delta(p.pills.last));
            }
            if(n0<10)Target(pool.Where(p=>Sustain(p)>0 && !usedRoots.Contains(Opening(p,mode))).OrderByDescending(Sustain).FirstOrDefault(),"follow");
            var peak0=PeakPair(raceLeader,mode);
            Target(pool.Where(p=>p.Both(10) && PeakPair(p,mode)!=peak0 && !usedRoots.Contains(Opening(p,mode)))
                .OrderBy(p=>p.Deadline()).ThenByDescending(p=>p.pills.Floor(10)).FirstOrDefault(),"shift");
            foreach(var p in best)if(roots.Count<3)Target(p,"cutoff");
            status("历史反求");
            for(int ri=0;ri<roots.Count;ri++){
                long now=clock.ElapsedMilliseconds;
                if(now+180>=reverseUntil)break;
                long end=now+(reverseUntil-now)/Math.Min(roots.Count-ri,Math.Max(1,(int)((reverseUntil-now)/210)));
                try{
                    int synthOne=0,handRowsOne=0;
                    var list=Counters(hrace,roots[ri],Window85(guesses85,ri),likelihood94,sample94++,ct,maybePartial,()=>end-clock.ElapsedMilliseconds,out synthOne,out handRowsOne,CountProbe,Observe("initial",ri));
                    if(audit)targets.Add(new {phase="initial",index=ri,role=roles[ri],cards=roots[ri].cards,ms=clock.ElapsedMilliseconds-now,kept=list.Count});
                    counterSynth+=synthOne;counterHandRows+=handRowsOne;
                    if(list.Count>0)histAltSides[roots[ri]]=list;
                }catch(OperationCanceledException){throw;}
                catch(Exception ex){counterError=ex.Message;}
            }
            previous92=Previous92(cmd,packet,roundNo,anchor.board.Count,mode);
            if(previous92!=null){
                stages["previousRound92"]=roundNo-1;
                long start92=clock.ElapsedMilliseconds;
                long deadline92=Math.Min(singleUntil,start92+700);
                if(deadline92-start92>=180){
                    try{
                        status("反推对手针对上轮实战牌序的拆招");
                        stages["searched92"]=1;
                        replies92=Counters(hrace,previous92,Window85(guesses85,roots.Count),likelihood94,sample94++,ct,maybePartial,
                            ()=>deadline92-clock.ElapsedMilliseconds,out int syn92,out int hand92,CountProbe,Observe("previous",0));
                        counterSynth+=syn92;counterHandRows+=hand92;
                        stages["replies92"]=replies92.Count;
                        if(audit)targets.Add(new {phase="previous",role="actual",cards=previous92.cards,kept=replies92.Count});
                    }catch(OperationCanceledException){throw;}catch(Exception){stages["error92"]=1;}
                    stages["ms92"]=(int)(clock.ElapsedMilliseconds-start92);
                }
            }
            Mark("reverse");
            groups=new[]{new List<Obj>{(Obj)histReq["foe"]},new List<Obj>(),new List<Obj>(),new List<Obj>()};
            var seenSides=new HashSet<string>{SideKey(groups[0][0])};
            if(latestReq!=null && latestRound!=historyRound){
                var latestSide=(Obj)latestReq["foe"];
                if(seenSides.Add(SideKey(latestSide)))groups[1].Add(latestSide);
            }
            for(int k=0;k<8;k++)foreach(var p in roots){
                if(!histAltSides.TryGetValue(p,out var list)||k>=list.Count)continue;
                var s=(Obj)list[k]["side"];
                if(seenSides.Add(SideKey(s)))groups[1].Add(s);
            }
            if(previous92!=null){
                int added=0;
                foreach(var reply in replies92){
                    var side=(Obj)reply["side"];
                    if(seenSides.Add(SideKey(side))){groups[1].Add(side);historical92.Add(side);added++;}
                }
                stages["added92"]=added;
            }
            source=groups[0][0];
            var board=Json.GetArray(source,"cards");
            int dreamSlot=board.FindIndex(x=>Convert.ToInt32(x)==348);
            int defenseSlot=BattleMode.Defense(mode)?board.FindIndex(x=>Race.IsSong(Convert.ToInt32(x))):-1;
            var inserts=Enumerable.Range(0,board.Count).Where(i=>!(BattleMode.Defense(mode)&&i==defenseSlot)&&!(BattleMode.Dream(mode)&&i==dreamSlot)).ToArray();
            // Only observed families with a verified base ID. Never add a mode-defining card.
            int BaseId(int id){
                var card=Json.GetObject(BattleCards,N(id));
                if(card==null||id<=0||id==348||Race.IsSong(id))return 0;
                int lv=1+(int)Json.GetNumber(card,"r",0);
                int b=id-10000*(lv-1);
                var low=Json.GetObject(BattleCards,N(b));
                return b>0 && low!=null && Json.GetString(low,"n","")==Json.GetString(card,"n","-")?b:0;
            }
            var types=(Json.GetArray(packet,"foeBoards")??new Items()).OfType<Obj>()
                .Where(x=>Json.GetNumber(x,"round",0)>0 && Json.GetNumber(x,"round",0)<Json.GetNumber(req,"round",0))
                .OrderByDescending(x=>Json.GetNumber(x,"round",0)).Take(3)
                .SelectMany(x=>Json.GetArray(x,"cards")??new Items()).Select(x=>BaseId(Convert.ToInt32(x))).Where(i=>i>0).Distinct().ToList();
            var probeInputs=roots.Select(p=>Json.ParseObject(hrace.PredictCheck(p,false,null))).ToArray();
            var risks=new Dictionary<Obj,int>();
            int Threat(Obj s){
                if(risks.TryGetValue(s,out int prior))return prior;
                foreach(var input in probeInputs)input["foe"]=s;
                var rows=Json.GetArray(Call(predict_batch,Json.Serialize(probeInputs)),"results");
                batchCalls++;
                int totalRisk=0;
                int Risk(Hit h)=>h.won?h.moves:100-Math.Min(10,h.moves);
                for(int i=0;i<roots.Count;i++){
                    var hit=Plan.Read((Obj)rows[i],roots[i].cards);
                    hit.mode=mode;
                    totalRisk+=!hrace.CheckRules(hit,roots[i])?100:
                        BattleMode.First(mode)?Risk(hit.first):BattleMode.Last(mode)?Risk(hit.last):Math.Max(Risk(hit.first),Risk(hit.last));
                }
                ct.ThrowIfCancellationRequested();
                return risks[s]=totalRisk;
            }
            var held95=Json.GetArray(source,"handCards")??new Items();
            var choices95=held95.Select(x=>Convert.ToInt32(x)).Concat(guesses85.Select(x=>Convert.ToInt32(x)))
                .Concat(types).Where(id=>BaseId(id)>0).Distinct().ToArray();
            void Probe(int group,IEnumerable<Obj> options,long until,int edit=6){
                Obj danger=null;int max=-1;
                foreach(var s in options){
                    if(clock.ElapsedMilliseconds>=until)break;
                    if(!seenSides.Add(SideKey(s)))continue;
                    int risk=Threat(s);
                    if(risk>max){danger=s;max=risk;}
                }
                if(danger!=null){groups[group].Add(danger);if(group==2)edits95[danger]=edit;}
            }
            // Held copies are moved to the board, not cloned. Newly inferred cards
            // are hypothetical draws. A replacement never downgrades its own family.
            Obj Edit95(int up,int slot,int added,int other=-1,int second=0){
                var row=new Items(board);var hand=new Items(held95);
                if(up>=0){
                    int before=Convert.ToInt32(row[up]);
                    hand.Remove(before);row[up]=before+10000;
                }
                foreach(int pos in new[]{slot,other}){
                    if(pos<0)continue;
                    int next=pos==slot?added:second;
                    int old=Convert.ToInt32(board[pos]);
                    if(old>0 && BaseId(old)==BaseId(next))return null;
                    hand.Remove(next);
                    if(old>0)hand.Add(old);
                    row[pos]=next;
                }
                return new Obj(source){["cards"]=row,["handCards"]=hand};
            }
            IEnumerable<Obj> Changes(int a,int b,int up=-1){
                foreach(int i in inserts)foreach(int j in b==0?new[]{-1}:inserts){
                    if(i==up||i==j||j>=0&&(j==up||a==b&&i>j))continue;
                    if(up>=0 && BaseId(a)==BaseId(Convert.ToInt32(board[up])))continue;
                    var side=Edit95(up,i,a,j,b);
                    if(side!=null)yield return side;
                }
            }
            try{
                status("推演原位升级、换牌与组合变化");
                var ups95=new List<int>();
                // Reserve part of the existing variation budget for combination edits.
                long one95=Math.Max(singleUntil,clock.ElapsedMilliseconds+(counterUntil-clock.ElapsedMilliseconds)/3);
                long mixed95=one95+(counterUntil-one95)/2;
                foreach(int i in inserts){
                    int id=Convert.ToInt32(board[i]),b=BaseId(id);
                    if(b==0||id-b>=20000||BaseId(id+10000)!=b)continue;
                    ups95.Add(i);
                    Probe(2,new[]{Edit95(i,-1,0)},one95,1);
                }
                foreach(int a in choices95)Probe(2,Changes(a,0),one95,2);
                // Rotate the starting upgrade slot, keeping one threatening placement per pair.
                for(int cycle=0;cycle<ups95.Count && clock.ElapsedMilliseconds<mixed95;cycle++){
                    for(int g=0;g<choices95.Length && clock.ElapsedMilliseconds<mixed95;g++){
                        int slot=ups95[(cycle+g)%ups95.Count];
                        Probe(2,Changes(choices95[g],0,slot),mixed95,3);
                    }
                }
                var rng=new Random(42);
                var pairs=choices95.SelectMany((a,i)=>choices95.Skip(i).Select(b=>new{a,b})).OrderBy(_=>rng.Next());
                foreach(var pair in pairs){
                    if(clock.ElapsedMilliseconds>=counterUntil)break;
                    Probe(3,Changes(pair.a,pair.b).OrderBy(_=>rng.Next()).Take(6),counterUntil);
                }
                foreach(var g in groups){
                    foreach(var s in g){if(clock.ElapsedMilliseconds>=counterUntil)break;Threat(s);}
                    g.Sort((x,y)=>(risks.TryGetValue(y,out int ry)?ry:-1).CompareTo(risks.TryGetValue(x,out int rx)?rx:-1));
                }
            }catch(OperationCanceledException){throw;}catch(Exception ex){counterError=ex.Message;}
            Mark("newCards");
            var replies=groups.Where(g=>g.Count>0).Select(g=>g[0])
                .OrderByDescending(side=>risks.TryGetValue(side,out int risk)?risk:0).ToList();

            if(groups[1].Count>1)replies.Add(groups[1][1]);
            var seedRace=new Race(current,mode,rules,moves);
            seedRace.Options(false,turns);seedRace.candidates.Clear();
            foreach(var seed in seeds.Take(18))seedRace.Reuse(seed);
            long seedUntil=Math.Min(clock.ElapsedMilliseconds+300,reviewUntil);
            while(seedRace.at<seedRace.candidates.Count && clock.ElapsedMilliseconds<seedUntil)VerifyNext(seedRace);
            harvest(seedRace);
            if(replies.Count>0)status("针对性求解");

            for(int ri=0;ri<replies.Count;ri++){
                long now=clock.ElapsedMilliseconds;
                long end=now+(reviewUntil-now)/(replies.Count-ri);
                if(end-now<140)break;
                try{
                    var sub=Json.ParseObject(Json.Serialize(histReq));
                    sub["foe"]=replies[ri];
                    var ar=new Race(Json.Serialize(sub),mode,rules,moves);
                    ar.Options(false,turns);
                    var solve=Json.ParseObject(ar.Solve());
                    solve["timeLimitMs"]=(int)Math.Min(320,(end-now)*2/3);
                    solve["topN"]=36;
                    var answer=Job(true,Json.Serialize(solve),ct,maybePartial);
                    replySearches++;
                    foreach(Obj item in Json.GetArray(answer,"best")??new Items()){
                        var row=Json.GetArray(item,"cards");
                        var slots=Json.GetObject(item,"enchantGrids");
                        if(row==null||slots==null||slots.Count==0)continue;
                        string key=string.Join(",",row);
                        if(!grids.ContainsKey(key))grids.Add(key,slots);
                    }
                    var back=new Race(current,mode,rules,moves);
                    back.Options(scoreTiPo,turns);back.candidates.Clear();
                    back.Accept(answer);
                    priority.Add(back.candidates.ToList());
                    back.candidates.RemoveAll(c=>poolKeys.ContainsKey(string.Join(",",c)));
                    if(back.candidates.Count>12)back.candidates.RemoveRange(12,back.candidates.Count-12);
                    while(back.at<back.candidates.Count && clock.ElapsedMilliseconds<end)
                        VerifyNext(back);
                    harvest(back);maybePartial();
                }catch(OperationCanceledException){throw;}
                catch(Exception ex){counterError=ex.Message;}
            }
                Mark("responses");
                preResumeCount=pool.Count;
                if(!resumed){
                    resumed=true;
                    searchUntil=Math.Min(budgetMs*21/30,clock.ElapsedMilliseconds+budgetMs*5/30);
                    goto SearchOriginal;
                }
            }
            Mark("resume");
            stages["added"]=pool.Count-preResumeCount;
            int target=(int)Math.Max(100,Math.Min(200,(budgetMs-clock.ElapsedMilliseconds)/30));
            eval=best.Where(p=>p!=null).Distinct().ToList();
            priority.Add(seeds);
            for(int i=0;i<12 && eval.Count<target/2;i++)foreach(var batch in priority){
                if(i>=batch.Count||eval.Count>=target/2)continue;
                if(poolKeys.TryGetValue(string.Join(",",batch[i]),out var q) && !eval.Contains(q))eval.Add(q);
            }
            int horizon=Math.Min(10,fastest+1);
            var late=pool.Skip(preResumeCount).OrderByDescending(p=>p.pills.Floor(horizon)).ToList();
            var byDamage=pool.OrderByDescending(p=>p.pills.Floor(horizon)).ToList();
            var bySpeed=pool.OrderBy(p=>p.Both(10)?p.Deadline():11).ThenByDescending(p=>p.Floor(10)).ToList();
            // Use the same cutoff for everyone. A truncated run is not zero follow-up.
            int cutoff=Math.Min(10,fastest);
            int At(Plan p,int t)=>t>10 || p.pills.Short(t)?-1:p.pills.Floor(t);
            int Tail(Plan p,int k){
                if(At(p,cutoff+k)<0)return -1;
                int Delta(Hit h)=>h.Damage(cutoff+k)-h.Damage(cutoff);
                return BattleMode.First(mode)?Delta(p.pills.first):BattleMode.Last(mode)?Delta(p.pills.last):
                    Math.Min(Delta(p.pills.first),Delta(p.pills.last));
            }
            int Follow(Plan p)=>Math.Max(0,Tail(p,1))+Math.Max(0,Tail(p,2));
            var lanes=new List<List<Plan>>{late,bySpeed,byDamage,
                pool.OrderByDescending(p=>At(p,2)).ToList(),pool.OrderByDescending(Follow).ToList()};
            if(scoreTiPo)lanes.Add(pool.OrderByDescending(p=>Gain91(p)).ToList());
            for(int i=0;i<pool.Count && eval.Count<target;i++)
                foreach(var lane in lanes)
                    if(i<lane.Count && !eval.Contains(lane[i]) && eval.Count<target)eval.Add(lane[i]);
            stages["initial"]=eval.Count;
            stages["lateAdmitted"]=eval.Intersect(late).Count();
            foreach(var p in eval)trace[p]="initial";
            // A solve may recommend a different own rune. Replay both baselines before admission.
            int variantsLeft=5;
            foreach(var p in eval.ToArray()){
                if(clock.ElapsedMilliseconds>=budgetMs*22/30||variantsLeft==0)break;
                if(!grids.TryGetValue(string.Join(",",p.cards),out var map))continue;
                var placement=new Obj(p.slots);
                foreach(var kv in map){
                    if(int.TryParse(kv.Key,out int id)&&IsGrid(id)&&Race.Owned(me,id)&&!placement.ContainsKey(kv.Key))
                        placement[kv.Key]=kv.Value;
                }
                if(placement.Count==p.slots.Count)continue;
                try{
                    var proposal=new Plan{cards=p.cards,slots=placement,handAfter=p.handAfter};
                    Plan Replay(bool pills){
                        var r=Plan.Read(Job(false,anchor.PredictCheck(proposal,pills,null),ct,maybePartial),p.cards);
                        r.mode=mode;r.valid=anchor.CheckRules(r,proposal);r.slots=placement;
                        return r;
                    }
                    var alt=Replay(false);alt.pills=Replay(true);alt.trainingRank=p.trainingRank;
                    alt.handAfter=p.handAfter;alt.pills.handAfter=p.handAfter;
                    alt.synthesized=p.synthesized;alt.pills.synthesized=p.synthesized;
                    if(alt.valid&&alt.pills.valid){
                        eval.Add(alt);variants.Add(alt);trace[alt]="initial";variantsLeft--;
                    }
                }catch(OperationCanceledException){throw;}catch(Exception ex){counterError=ex.Message;}
            }
            status("综合验算");
            var counts=new int[4];
            var columns=new List<Tuple<int,int[],int[],int[]>>();
            var boards87=new List<object>();
            var traces90=new Dictionary<Plan,Tags90.Step[][]>();
            var columns90=new List<Plan[]>();
            var moves88=new Dictionary<Plan,byte[]>();
            var columns88=new List<byte[][]>();
            try{
                var samples=RuneSamples(hrace,gridIds,history,out int perSide,out int[] duel,out int[] recent);
                // Stability is an evidence weight, not an estimated win probability.
                var records=(Json.GetArray(packet,"foeBoards")??new Items()).OfType<Obj>()
                    .Where(x=>Json.GetNumber(x,"round",0)>0 && Json.GetNumber(x,"round",0)<roundNo)
                    .OrderByDescending(x=>Json.GetNumber(x,"round",0)).Take(4).ToList();
                int[] BoardOf(Obj row)=>(Json.GetArray(row,"cards")??new Items()).Select(x=>Convert.ToInt32(x)).ToArray();
                if(records.Count>=2){
                    var lastBoard=BoardOf(records[0]);
                    var families=lastBoard.Where(x=>x>0).Distinct().ToArray();
                    double stability=records.Skip(1).Average(row=>{
                        var prior=BoardOf(row);
                        double common=families.Intersect(prior).Count()/(double)Math.Max(1,families.Length);
                        double ordered=lastBoard.Zip(prior,(a,b)=>a>0 && a==b?1:0).Sum()/(double)Math.Max(1,lastBoard.Length);
                        return .6*common+.4*ordered;
                    });
                    int delta=(int)Math.Round(24*(stability-.5));
                    if(new[]{3,5,8,11}.Contains((int)roundNo))delta-=4;
                    if(historyRound<roundNo-1)delta-=3;
                    if(duel!=null && recent!=null && duel.SequenceEqual(recent))delta+=2;
                    delta=Math.Max(-15,Math.Min(15,delta));
                    int uncertainty=Math.Min(5,possible.Count);
                    weights=new[]{35+delta,25-delta/2,25-delta+delta/2+5-uncertainty,10+uncertainty};
                }
                string Input91(Plan p){
                    var request=Json.ParseObject(hrace.PredictCheck(p,false,null));
                    request.Remove("foe");
                    request["reviewOrder"]=BattleMode.First(mode)?"first":BattleMode.Last(mode)?"last":"both";
                    var json=Json.Serialize(request);
                    return json.Substring(0,json.Length-1)+",\"foe\":";
                }
                var inputs=eval.ToDictionary(p=>p,Input91);
                var cache=new Dictionary<Tuple<Obj,Plan>,List<Tuple<int[],int,Plan>>>();
                int stored=0,merged=0,simulated=0;
                bool Equivalent(int[] prior,int[] next,int mask){
                    for(int i=0;i<next.Length;i++){
                        if(prior[i]==next[i])continue;
                        // Moving a rune is safe only if neither position was ever tested.
                        if(mask<0 || gridIds[i]<13001 || gridIds[i]>13023 ||
                            (mask & ((1<<prior[i]) | (1<<next[i])))!=0)return false;
                    }
                    return true;
                }
                Plan[] TestColumn(Obj side,int[] slot,long until){
                    var hits=new Plan[eval.Count];
                    var pending=new List<int>();
                    for(int j=0;j<eval.Count;j++){
                        if(cache.TryGetValue(Tuple.Create(side,eval[j]),out var entries)){
                            foreach(var entry in entries){
                                if(!Equivalent(entry.Item1,slot,entry.Item2))continue;
                                hits[j]=entry.Item3;
                                if(!entry.Item1.SequenceEqual(slot))merged++;
                                cacheHits++;
                                break;
                            }
                        }
                        if(hits[j]==null)pending.Add(j);
                    }
                    if(pending.Count==0)return hits;
                    int[] foeBoard88=((System.Collections.IEnumerable)side["cards"]).Cast<object>().Select(id=>Convert.ToInt32(id)).ToArray();
                    var temp=new Obj(Json.GetObject(side,"xianMoTempDatas")??new Obj());
                    for(int j=0;j<gridIds.Length;j++)temp[N(gridIds[j])]=slot[j];
                    var suffix=Json.Serialize(new Obj(side){["xianMoTempDatas"]=temp})+"}";
                    for(int start=0;start<pending.Count;start+=16){
                        ct.ThrowIfCancellationRequested();
                        if(clock.ElapsedMilliseconds>=until)return null;
                        var chunk=pending.Skip(start).Take(16).ToArray();
                        var reply=Call(predict_batch,"["+string.Join(",",chunk.Select(j=>inputs[eval[j]]+suffix))+"]");
                        batchCalls++;
                        simulated+=chunk.Length;
                        var rows=Json.GetArray(reply,"results");
                        if(rows==null || rows.Count!=chunk.Length)throw new InvalidDataException("批量验算返回数量异常");
                        for(int i=0;i<chunk.Length;i++){
                            int j=chunk[i];
                            var p=eval[j];
                            var row=(Obj)rows[i];
                            var runs=Json.GetArray(row,"runs").Cast<Obj>().ToList();
                            Plan hit;
                            if(BattleMode.First(mode)||BattleMode.Last(mode)){
                                // Only the selected order is used by the review predicates.
                                var run=runs.Last();
                                if(Json.GetBool(run,"meFirst",false)!=BattleMode.First(mode))
                                    throw new InvalidDataException("验算顺序不符");
                                var single=Hit.Read(run);
                                hit=new Plan{cards=p.cards,first=single,last=single};
                            }else hit=Plan.Read(row,p.cards);
                            hit.mode=mode;
                            hit.valid=hrace.CheckRules(hit,p);
                            hits[j]=hit;
                            moves88[hit]=OppMoves88(runs,foeBoard88);
                            collect90.Start();
                            traces90[hit]=Tags90.Capture(runs);
                            collect90.Stop();
                            if(audit)actualTraces[hit]=string.Join(";",runs.Where(r=>
                                Json.GetBool(r,"meFirst",false)?!BattleMode.Last(mode):!BattleMode.First(mode))
                                .Select(r=>OppTrace(r,out _)));
                            if(stored>=6000 || runs.Any(run=>Json.GetBool(run,"random",false)))continue;
                            int mask=0;
                            foreach(var run in runs)mask|=(int)Json.GetNumber(run,"checkedFoeSlots",-1);
                            var key=Tuple.Create(side,p);
                            if(!cache.TryGetValue(key,out var entries))
                                cache[key]=entries=new List<Tuple<int[],int,Plan>>();
                            entries.Add(Tuple.Create(slot,mask,hit));
                            stored++;
                        }
                        maybePartial();
                    }
                    return hits;
                }
                var openings=eval.ToDictionary(p=>p,p=>Opening(p,mode));
                stages["poolPaths"]=pool.Select(p=>Opening(p,mode)).Distinct().Count();
                stages["initialPaths"]=openings.Values.Distinct().Count();
                var patterns=eval.ToDictionary(p=>p,p=>new List<bool>());
                var screenWins=eval.ToDictionary(p=>p,p=>0);
                var speed=eval.ToDictionary(p=>p,p=>0);
                var gains=eval.ToDictionary(p=>p,p=>0);
                void Screen(string name,int limit,IEnumerable<Obj> opponents,int slotIndex,long until){
                    foreach(var opponent in opponents){
                        if(clock.ElapsedMilliseconds>=until)break;
                        var result=TestColumn(opponent,samples[slotIndex%samples.Count],until);
                        if(result==null)break;
                        for(int j=0;j<eval.Count;j++){
                            var hit=result[j];var p=eval[j];patterns[p].Add(hit.WonBoth());
                            if(!hit.WonBoth())continue;
                            screenWins[p]++;speed[p]+=hit.Deadline();gains[p]+=Gain91(hit);
                        }
                    }
                    var order=eval.OrderByDescending(p=>screenWins[p]).ThenByDescending(p=>scoreTiPo?gains[p]:0)
                        .ThenBy(p=>speed[p]).ThenByDescending(p=>p.pills.Floor(horizon)).ToList();
                    var used=new HashSet<string>();var shortlist=new List<Plan>();
                    void Keep(Plan p,string lane,bool repeat=false){
                        if(p==null || shortlist.Count>=limit || shortlist.Contains(p))return;
                        if(!used.Add(openings[p]) && !repeat)return;
                        shortlist.Add(p);
                        if(audit)laneLog[p]=name+"/"+lane;
                    }
                    // A reserved path goes to its exact fastest variant. Give all
                    // remaining lanes a distinct opening before allowing duplicates.
                    Plan top=order[0];
                    int coverage=Math.Max(1,limit*4/10);
                    foreach(var p in order){
                        if(shortlist.Count>=coverage)break;
                        if(p!=best[0] && openings[p]==openings[best[0]] && p!=top)continue;
                        Keep(p,"coverage");
                    }
                    Keep(best[0],"race",true);
                    int Rescue(Plan p)=>patterns[p].Where((win,i)=>win && !patterns[top][i]).Count();
                    bool Fresh(Plan p)=>!used.Contains(openings[p]);
                    Keep(order.Where(p=>Fresh(p)&&Rescue(p)>0).OrderByDescending(Rescue).FirstOrDefault(),"rescue");
                    var near=order.Where(p=>screenWins[p]>=screenWins[top]-Math.Max(1,patterns[top].Count/4)).ToList();
                    Keep(near.Where(p=>Fresh(p)&&At(p,2)>0).OrderByDescending(p=>At(p,2)).FirstOrDefault(),"early");
                    Keep(near.Where(p=>Fresh(p)&&Follow(p)>0).OrderByDescending(Follow).FirstOrDefault(),"follow");
                    var peak=PeakPair(top,mode);
                    Keep(near.FirstOrDefault(p=>Fresh(p)&&PeakPair(p,mode)!=peak),"burst");
                    if(scoreTiPo)Keep(near.Where(p=>Fresh(p)&&Gain91(p)>0).OrderByDescending(p=>Gain91(p)).FirstOrDefault(),"training");
                    foreach(var p in order)Keep(p,"path");
                    foreach(var p in order)Keep(p,"fill",true);
                    // V86 P0: append only. Probe existing upgrade and counter boards
                    // within this pass's deadline, without changing cumulative scores.
                    if(name=="history"){
                        int original86=shortlist.Count;
                        var probes86=new List<HashSet<Plan>>();
                        var remaining86=order.Where(p=>!shortlist.Contains(p)).ToList();
                        if(remaining86.Count>0){
                            var boards86=groups[2].Take(1).Concat(groups[1].Skip(2).Take(1))
                                .Concat(groups[2].Skip(1).Take(1)).Concat(groups[1].Skip(3).Take(1));
                            foreach(var side86 in boards86){
                                if(clock.ElapsedMilliseconds>=until)break;
                                var hits86=TestColumn(side86,samples[0],until);
                                if(hits86==null)break;
                                probes86.Add(new HashSet<Plan>(eval.Where((p,j)=>hits86[j].WonBoth())));
                            }
                        }
                        while(remaining86.Count>0 && shortlist.Count<original86+8){
                            var weights86=probes86.Select(h=>1.0/((1+h.Count)*(1+shortlist.Count(h.Contains)))).ToArray();
                            double Rare86(Plan p)=>probes86.Select((h,j)=>h.Contains(p)?weights86[j]:0.0).Sum();
                            var pick86=remaining86.OrderByDescending(Rare86).ThenByDescending(Fresh).First();
                            remaining86.Remove(pick86);
                            shortlist.Add(pick86);
                            used.Add(openings[pick86]);
                            if(audit)laneLog[pick86]="history/extra86";
                        }
                        stages["base86"]=original86;
                        stages["added86"]=shortlist.Count-original86;
                        stages["probes86"]=probes86.Count;
                    }
                    stages[name+"Paths"]=used.Count;
                    eval=shortlist;
                    foreach(var p in eval)trace[p]=name;
                    stages[name]=eval.Count;
                }
                long remainingReview=Math.Max(0,budgetMs-clock.ElapsedMilliseconds);
                long screenStart=clock.ElapsedMilliseconds;
                int scale=(int)Math.Min(10,remainingReview/650);
                Mark("admission");
                Screen("history",40+2*scale,groups[0].Concat(groups[1].Take(2)),0,screenStart+remainingReview/6);
                Mark("historyScreen");
                // Use the same deadline for the entire second pass. First review
                // the aggregate winner, then untested paths surviving screening.
                long counterEnd=screenStart+remainingReview/3;
                var extra=new List<Plan>{eval[0]};
                var seenRoot=new HashSet<string>(histAltSides.Keys.Select(p=>Opening(p,mode))){openings[eval[0]]};
                foreach(var p in new[]{best[0],eval.OrderByDescending(Follow).First(),
                    eval.FirstOrDefault(p=>PeakPair(p,mode)!=PeakPair(eval[0],mode))})
                    if(p!=null && seenRoot.Add(openings[p]))extra.Add(p);
                var known=new HashSet<string>(groups.SelectMany(g=>g).Select(SideKey));
                var extras=new List<List<Obj>>();
                for(int i=0;i<extra.Count && counterEnd-clock.ElapsedMilliseconds>200;i++){
                    long now=clock.ElapsedMilliseconds;
                    long end=now+(counterEnd-now)/Math.Min(extra.Count-i,Math.Max(1,(int)((counterEnd-now)/220)));
                    var counterList=Counters(hrace,extra[i],Window85(guesses85,i+1),likelihood94,sample94++,ct,maybePartial,
                        ()=>end-clock.ElapsedMilliseconds,out int synthesis,out int handRows,CountProbe,Observe("second",i));
                    counterSynth+=synthesis;counterHandRows+=handRows;
                    extras.Add(counterList);
                    if(audit)targets.Add(new {phase="second",index=i,role=i==0?"aggregate":"distinct",cards=extra[i].cards,
                        ms=clock.ElapsedMilliseconds-now,kept=counterList.Count});
                }
                for(int k=0;k<8 && secondCounters<8;k++)foreach(var batch in extras){
                    if(k>=batch.Count || secondCounters>=8)continue;
                    var side=(Obj)batch[k]["side"];
                    if(known.Add(SideKey(side)))groups[1].Insert(secondCounters++,side);
                }
                Mark("secondReverse");
                // V84 P0. Re-counter each retained reply against the same target.
                // Keep all original replies. A hypothetical upgrade consumes no
                // observed hand card, just like the original single-upgrade probe.
                var target84=new Dictionary<Obj,Plan>();
                foreach(var entry84 in histAltSides)
                    foreach(var reply84 in entry84.Value)target84[(Obj)reply84["side"]]=entry84.Key;
                for(int n84=0;n84<extras.Count;n84++)
                    foreach(var reply84 in extras[n84])target84[(Obj)reply84["side"]]=extra[n84];
                foreach(var reply in replies92)target84[(Obj)reply["side"]]=previous92;
                long end84=screenStart+remainingReview*42/100;
                int tested84=0,kept84=0,moved84=0;
                bool Upgrade84(int id){
                    if(id<=0 || id==348 || Race.IsSong(id))return false;
                    var card=Json.GetObject(BattleCards,N(id));
                    var up=Json.GetObject(BattleCards,N(id+10000));
                    if(card==null || up==null)return false;
                    int rank84=(int)Json.GetNumber(card,"r",2);
                    if(rank84<0 || rank84>=2 || Json.GetNumber(up,"r",-1)!=rank84+1)return false;
                    var low=Json.GetObject(BattleCards,N(id-10000*rank84));
                    string name84=Json.GetString(card,"n","");
                    return low!=null && name84!="" && Json.GetString(low,"n","")==name84 && Json.GetString(up,"n","")==name84;
                }
                foreach(var original84 in groups[1].ToArray()){
                    if(clock.ElapsedMilliseconds>=end84)break;
                    if(!target84.TryGetValue(original84,out var against84))continue;
                    ct.ThrowIfCancellationRequested();
                    var prior84=Json.GetArray(original84,"cards");
                    var variants84=new List<Obj>();
                    var from84=new List<int>();var to84=new List<int>();
                    var local84=new HashSet<string>();
                    for(int from=0;from<prior84.Count;from++){
                        int id=Convert.ToInt32(prior84[from]);
                        if(!Upgrade84(id))continue;
                        for(int to=0;to<prior84.Count;to++){
                            var row84=new Items(prior84);row84.RemoveAt(from);row84.Insert(to,id+10000);
                            var side84=new Obj(original84){["cards"]=row84};
                            var key84=SideKey(side84);
                            if(known.Contains(key84)||!local84.Add(key84))continue;
                            variants84.Add(side84);from84.Add(from);to84.Add(to);
                        }
                    }
                    if(variants84.Count==0)continue;
                    var req84=Json.ParseObject(hrace.PredictCheck(against84,false,null));
                    var best84=new[]{-1,-1};var risk84=new[]{int.MinValue,int.MinValue};
                    int Risk84(Hit hit84)=>hit84.won?hit84.moves:100-hit84.moves;
                    for(int at84=0;at84<variants84.Count && clock.ElapsedMilliseconds<end84;at84+=16){
                        var requests84=variants84.Skip(at84).Take(16).Select(v=>new Obj(req84){["foe"]=v}).ToArray();
                        var rows84=Json.GetArray(Call(predict_batch,Json.Serialize(requests84)),"results");
                        batchCalls++;
                        if(rows84==null || rows84.Count!=requests84.Length)throw new InvalidDataException("升级拆招验算返回数不符");
                        tested84+=rows84.Count;
                        for(int j84=0;j84<rows84.Count;j84++){
                            int ix84=at84+j84;
                            var hit84=Plan.Read((Obj)rows84[j84],against84.cards);
                            int value84=BattleMode.First(mode)?Risk84(hit84.first):BattleMode.Last(mode)?Risk84(hit84.last):
                                Math.Max(Risk84(hit84.first),Risk84(hit84.last));
                            int kind84=from84[ix84]==to84[ix84]?0:1;
                            if(value84>risk84[kind84]){
                                best84[kind84]=ix84;risk84[kind84]=value84;
                            }
                        }
                    }
                    foreach(int ix84 in best84){
                        if(ix84<0)continue;
                        var added84=variants84[ix84];
                        if(!known.Add(SideKey(added84)))continue;
                        if(historical92.Contains(original84))historical92.Add(added84);groups[1].Add(added84);kept84++;
                        if(from84[ix84]!=to84[ix84])moved84++;
                        if(audit)upgrades84.Add(new {original=prior84,cards=added84["cards"],from=from84[ix84],to=to84[ix84],target=against84.cards});
                    }
                }
                stages["upgradeTested84"]=tested84;stages["upgradeKept84"]=kept84;stages["upgradeMoved84"]=moved84;
                Mark("upgradeReverse84");
                Screen("changes",15+scale*5/2,groups.Skip(1).SelectMany(g=>g.Take(2)),1,screenStart+remainingReview*45/100);
                Screen("final",5+scale*5/2,groups.SelectMany((g,i)=>g.Take(i==0?1:3)),2,screenStart+remainingReview/2);
                Mark("changeAndFinalScreen");
                // Recheck filled siblings in the same columns as the original finalists.
                var siblings91=new Dictionary<Plan,List<Plan>>();
                int added91=0;
                foreach(var src in eval.ToArray()){
                    if(src.Holes()==0||src.handAfter==null||added91>=10)continue;
                    var spare=src.handAfter.Where(x=>Convert.ToInt32(x)>0).ToList();
                    for(int k=0;k<spare.Count&&added91<10&&clock.ElapsedMilliseconds<budgetMs-500;k++){
                        var hand=new Items(spare);var cards=new Items(src.cards);
                        int limit=anchor.limit-cards.Count(x=>Race.Limited(Convert.ToInt32(x)));
                        for(int j=0;j<cards.Count;j++){
                            if(Convert.ToInt32(cards[j])!=0||anchor.FixedAt(j)!=0)continue;
                            for(int n=0;n<spare.Count;n++){
                                var card=spare[(n+k)%spare.Count];
                                bool restricted91=Race.Limited(Convert.ToInt32(card));
                                if((restricted91&&limit<=0)||!hand.Remove(card))continue;
                                cards[j]=card;if(restricted91)limit--;break;
                            }
                        }
                        if(cards.SequenceEqual(src.cards))continue;
                        var trial=new Plan{cards=cards,slots=src.slots,handAfter=hand,synthesized=src.synthesized};
                        var filled=eval.FirstOrDefault(t=>SameBoard82(t,trial));
                        if(filled==null){
                            var response=Call(predict_batch,"["+anchor.PredictCheck(trial,false,null)+","+anchor.PredictCheck(trial,true,null)+"]");
                            var results91=Json.GetArray(response,"results");if(results91==null||results91.Count!=2)continue;
                            Plan Baseline91(int i){
                                var z=Plan.Read((Obj)results91[i],cards);z.mode=mode;z.handAfter=hand;z.synthesized=src.synthesized;
                                z.valid=anchor.CheckRules(z,trial);z.slots=src.slots;return z;
                            }
                            filled=Baseline91(0);filled.pills=Baseline91(1);
                            if(!filled.valid||!filled.pills.valid)continue;
                            inputs[filled]=Input91(filled);
                            eval.Add(filled);variants.Add(filled);trace[filled]="final";added91++;
                        }
                        if(!siblings91.ContainsKey(src))siblings91[src]=new List<Plan>();
                        siblings91[src].Add(filled);
                    }
                }
                stages["filled91"]=added91;
                var totalGain=new double[7,eval.Count];
                stages["scheduled"]=groups.Sum(g=>g.Count)*samples.Count;
                stages["legalPerBoard"]=perSide;
                var contested=new Dictionary<Obj,int>();
                IEnumerable<Tuple<int,Obj,int[]>> Schedule(){
                    // Each pass visits every board once. Complete recorded slots before unknown ones.
                    int recorded=samples.TakeWhile(slot=>MatchSlots(slot,duel)||MatchSlots(slot,recent)).Count();
                    for(int n=0;n<samples.Count;n++){
                        var ordered=Enumerable.Range(0,7).Select(k=>new List<Obj>()).ToArray();
                        for(int lane=0;lane<groups.Length;lane++)foreach(var side in groups[lane])
                            ordered[Class95(lane,side)].Add(side);
                        ordered=ordered.Select(g=>g.OrderByDescending(side=>
                            contested.TryGetValue(side,out int value)?value:0).ToList()).ToArray();
                        for(int j=0;j<ordered.Max(g=>g.Count);j++){
                            for(int k=0;k<ordered.Length;k++){
                                if(j>=ordered[k].Count)continue;
                                var side=ordered[k][j];int lane95=k==0?0:k<=3?2:k<=5?1:3;
                                int index=n;
                                if(n>=recorded){
                                    int boundary=Math.Max(recorded,Math.Min(WorstRuneCheckLimit,samples.Count));
                                    int start=n<boundary?recorded:boundary;
                                    int width=(n<boundary?boundary:samples.Count)-start;
                                    int offset=groups[lane95].IndexOf(side);
                                    index=start+(n-start+offset)%width;
                                }
                                yield return Tuple.Create(lane95,side,samples[index]);
                            }
                        }
                    }
                }
                var kind95=new Dictionary<int[],int>();
                var ns=new int[7];
                foreach(var col in Schedule()){
                    int category95=Class95(col.Item1,col.Item2);
                    if(clock.ElapsedMilliseconds>=budgetMs)break;
                    var finalHits=TestColumn(col.Item2,col.Item3,budgetMs);
                    if(finalHits==null)break;
                    var kills=new int[eval.Count];var damages=new int[eval.Count];
                    for(int j=0;j<eval.Count;j++){
                        var hit=finalHits[j];
                        if(mandatory91&&((!BattleMode.Last(mode)&&hit.first.won&&!anchor.RequiredPlayed(hit.first))||
                           (!BattleMode.First(mode)&&hit.last.won&&!anchor.RequiredPlayed(hit.last))))invalid91.Add(eval[j]);
                        if(!hit.WonBoth())continue;
                        kills[j]=hit.Both(10)?hit.Deadline():11;
                        damages[j]=hit.Floor(10);
                        totalGain[category95,j]+=Gain91(hit);
                    }
                    // A split outcome can change the ranking. Prioritize its next placement
                    // while still completing the same set of tests for every finalist.
                    int victories=kills.Count(x=>x>0);
                    contested.TryGetValue(col.Item2,out int previous);
                    contested[col.Item2]=previous+Math.Min(victories,kills.Length-victories);
                    if(audit){
                        if(col.Item1==1)foreach(var hit in finalHits)retainedTraces.Add(actualTraces[hit]);
                        scenarioLog.Add(new {group=col.Item1,category95,cards=col.Item2["cards"],slots=col.Item3});
                    }
                    boards87.Add(col.Item2["cards"]);
                    kind95[kills]=category95;ns[category95]++;columns90.Add(finalHits);columns88.Add(finalHits.Select(h=>moves88[h]).ToArray());
                    counts[col.Item1]++;columns.Add(Tuple.Create(col.Item1,col.Item3,kills,damages));
                }
                Mark("jointReview");
                if(audit)stages["counterPaths"]=retainedTraces.Count;
                stages["merged"]=merged;
                stages["simulated"]=simulated;
                stages["completed"]=columns.Count;
                if(columns.Count>0){
                    primary=alternate=originalBest=masterBest=null;fillCoverage=null;coverage82Applied=false;
                    reviewed=eval.Count;sampleCounts=counts;
                    double denom=Enumerable.Range(0,7).Where(g=>ns[g]>0).Sum(g=>fixedShares[g]);
                    var rates=ns.Select((count,g)=>count>0?fixedShares[g]/denom/count:0).ToArray();
                    fixedCounts=ns;
                    appliedShares=rates.Select((v,g)=>v*ns[g]).ToArray();
                    double Rate(int lane,int[] keys)=>rates[kind95[keys]];
                    double Score(int i,int skip=-1)=>Math.Round(columns.Where(c=>c.Item3[i]>0&&(skip<0||c.Item3[skip]==0)).Sum(c=>Rate(c.Item1,c.Item3)),9);
                    double Training(int i,int only=-1)=>Enumerable.Range(0,7)
                        .Where(g=>only<0 || (only==1?g==4||g==5:g<=3)).Sum(g=>rates[g]*totalGain[g,i]);
                    double Speed(int i)=>Math.Round(columns.Sum(c=>Rate(c.Item1,c.Item3)*c.Item3[i]),9);
                    double Damage(int i)=>Math.Round(columns.Sum(c=>Rate(c.Item1,c.Item3)*c.Item4[i]),9);
                    var indices=Enumerable.Range(0,eval.Count).Where(j=>!invalid91.Contains(eval[j])).ToList();if(indices.Count==0)indices.AddRange(Enumerable.Range(0,eval.Count));
                    // A fill must preserve each winning prediction, not just aggregate score.
                    foreach(var entry in siblings91){
                        int old=eval.IndexOf(entry.Key);
                        foreach(var alt in entry.Value){
                            int j=eval.IndexOf(alt);
                            if(!indices.Contains(j)||alt.Holes()>=entry.Key.Holes()||scoreTiPo&&Training(j)<Training(old))continue;
                            if(columns.Any(c=>Rate(c.Item1,c.Item3)>0 && c.Item3[old]>0 && c.Item3[j]==0))continue;
                            if(indices.Count>1)indices.Remove(old);
                            break;
                        }
                    }
                    double Top91(int j)=>invalid91.Contains(eval[j])?0:Score(j);
                    double best91=indices.Max(Top91);
                    foreach(var j in indices)game91[eval[j]]=Score(j)>0?Math.Round(Training(j)/Score(j),1):0;
                    double Value91(int j){
                        double score=Top91(j),gap=best91-score;
                        if(!scoreTiPo||score<=0||gap>.030000001)return score;
                        // One extra point offsets 0.5 percentage points beyond the first point.
                        return best91+Training(j)*.005-Math.Max(0,gap-.01);
                    }
                    var ranked=indices.OrderByDescending(Value91).ThenByDescending(Top91).ThenByDescending(j=>!scoreTiPo?0:Training(j)).ThenBy(j=>eval[j].Holes()).ThenBy(j=>Speed(j)).ThenByDescending(j=>Damage(j)).ThenByDescending(j=>Follow(eval[j])).ToList();
                    int lead=ranked[0];
                    stages["fullScore"]=ranked.Count(j=>Score(j)==1);
                    stages["allFullScore"]=stages["fullScore"]==eval.Count?1:0;
                    if(audit && Score(lead)<=0)selectionAudit=ranked.Select(j=>new {
                        eval[j].cards,runeSlots=eval[j].slots,score=Score(j),gain=Training(j),speed=Speed(j),damage=Damage(j),
                        cutoff,d=At(eval[j],cutoff),d1=At(eval[j],cutoff+1),d2=At(eval[j],cutoff+2),
                        follow1=Tail(eval[j],1),follow2=Tail(eval[j],2),race=eval[j]==best[0],
                        kills=columns.Select(c=>c.Item3[j]).ToArray(),reason="no-scenario-win"
                    }).ToArray();

                    if(Top91(lead)>0){
                        primary=eval[lead];
                        // Do not promote near-duplicates with a changed unused tail.
                        bool Different(Plan a,Plan b){
                            int len=Math.Min(a.cards.Count,Math.Max(1,Math.Min(a.Deadline(),b.Deadline())*2));
                            return !a.cards.SequenceEqual(b.cards) && ((!BattleMode.Last(mode) && !a.first.played.Take(len).SequenceEqual(b.first.played.Take(len))) ||
                                (!BattleMode.First(mode) && !a.last.played.Take(len).SequenceEqual(b.last.played.Take(len))));
                        }
                        // Explain only changes visible in the verified action traces.

                        List<string> Explain(int j){
                            var tags=new List<string>();
                            var a=primary.pills;var b=eval[j].pills;
                            int Limit(Hit h)=>Math.Min(10,Math.Min(h.moves,(h==a.first||h==a.last)?primary.Deadline():eval[j].Deadline()));
                            var pairs=new List<Tuple<Hit,Hit>>();
                            if(!BattleMode.Last(mode))pairs.Add(Tuple.Create(a.first,b.first));
                            if(!BattleMode.First(mode))pairs.Add(Tuple.Create(a.last,b.last));
                            int When(Hit h,Func<int,bool> match){
                                int at=h.played.FindIndex(id=>match(id));
                                return at<0||h.playedAt[at]>Limit(h)?99:h.playedAt[at];
                            }
                            void Earlier(Func<int,bool> match,string text){
                                if(!pairs.All(x=>When(x.Item2,match)<When(x.Item1,match)))return;
                                int t=When(pairs[0].Item2,match);
                                tags.Add(pairs.All(x=>When(x.Item2,match)==t)?"第"+t+"动"+text:"提前"+text);
                            }
                            Earlier(id=>id==1000066||id==1010066||id==1020066,"开零式吸血");
                            Earlier(id=>id==9020011,"挂藤");
                            Earlier(Race.IsSong,"困仙");
                            int Peak(Hit h){
                                int peak=0,high=0;
                                for(int t=1;t<=Limit(h);t++){
                                    int delta=h.Damage(t)-h.Damage(t-1);
                                    if(delta>high){high=delta;peak=t;}
                                }
                                return peak;
                            }
                            if(pairs.All(x=>Peak(x.Item1)>0 && Peak(x.Item2)>0)){
                                int t=Peak(pairs[0].Item2);
                                string suffix=pairs.All(x=>Peak(x.Item2)==t)?"至第"+t+"动":"";
                                if(pairs.All(x=>Peak(x.Item2)>Peak(x.Item1)))tags.Add("爆发推迟"+suffix);
                                if(pairs.All(x=>Peak(x.Item2)<Peak(x.Item1)))tags.Add("爆发提前"+suffix);
                            }
                            // Second layer: damage shape and resource use, all
                            // from the already verified per-move traces above.
                            int PeakDelta(Hit h){
                                int high=0;
                                for(int t=1;t<=Limit(h);t++)
                                    high=Math.Max(high,h.Damage(t)-h.Damage(t-1));
                                return high;
                            }
                            double PeakShare(Hit h){
                                int total=h.Damage(Limit(h));
                                return total>0?(double)PeakDelta(h)/total:0;
                            }
                            int PlayedCount(Hit h){
                                int n=0;
                                for(int i=0;i<h.playedAt.Count;i++)if(h.playedAt[i]<=Limit(h))n++;
                                return n;
                            }
                            int NormalAttackCount(Hit h){
                                int n=0;
                                for(int i=0;i<h.played.Count;i++)
                                    if(h.played[i]==0 && h.playedAt[i]<=Limit(h))n++;
                                return n;
                            }
                            if(pairs.All(x=>PeakDelta(x.Item2)>PeakDelta(x.Item1)))
                                tags.Add("单动峰值更高");
                            if(pairs.All(x=>PeakShare(x.Item2)>=PeakShare(x.Item1)+.05))
                                tags.Add("集中爆发");
                            else if(pairs.All(x=>PeakShare(x.Item2)+.05<=PeakShare(x.Item1)))
                                tags.Add("持续输出");
                            int earlyN=Math.Min(2,Limit(pairs[0].Item2));
                            if(earlyN>0 && pairs.All(x=>x.Item2.Damage(earlyN)>x.Item1.Damage(earlyN)))
                                tags.Add(earlyN==1?"首动伤害更高":"前2动伤害更高");
                            if(pairs.All(x=>NormalAttackCount(x.Item2)<NormalAttackCount(x.Item1)))
                                tags.Add("少用普通攻击");
                            if(pairs.All(x=>PlayedCount(x.Item2)<PlayedCount(x.Item1))){
                                int cut=PlayedCount(pairs[0].Item1)-PlayedCount(pairs[0].Item2);
                                tags.Add(pairs.All(x=>PlayedCount(x.Item1)-PlayedCount(x.Item2)==cut)
                                    ?"少出"+cut+"张牌":"少出牌结束战斗");
                            }
                            return tags;
                        }
                        var diverse=ranked.Where(j=>j!=lead && Different(primary,eval[j])).ToList();
                        var options=diverse.Where(j=>Score(j)>=.70*Score(lead) && Score(j,lead)>=.01)
                            .OrderByDescending(j=>Score(j,lead)).ToList();
                        // Compare temporal shape only within the existing strength gate.
                        int Rhythm(int j){
                            var a=primary;var b=eval[j];
                            int Shape(Hit x,Hit y){
                                int end=Math.Min(cutoff,Math.Min(x.moves,y.moves));
                                if(end<1)return 0;
                                int Peak(Hit h)=>Enumerable.Range(1,end).OrderByDescending(t=>h.Damage(t)-h.Damage(t-1)).First();
                                double Share(Hit h,int t)=>(double)(h.Damage(t)-h.Damage(t-1))/Math.Max(1,h.Damage(end));
                                int u=Peak(x),v=Peak(y);
                                return (u!=v && Share(x,u)>0 && Share(y,v)>0?3:0)+(Share(y,v)+.05<=Share(x,u)?1:0);
                            }
                            int shape=BattleMode.First(mode)?Shape(a.pills.first,b.pills.first):BattleMode.Last(mode)?Shape(a.pills.last,b.pills.last):
                                Math.Min(Shape(a.pills.first,b.pills.first),Shape(a.pills.last,b.pills.last));
                            bool Improves(int x,int y)=>x>=0 && y>=x+Math.Max(5,x/10);
                            return shape+(Improves(At(a,2),At(b,2))?1:0)+(Improves(Tail(a,1),Tail(b,1))?2:0)+(Improves(Tail(a,2),Tail(b,2))?1:0);
                        }
                        double Gap(int j)=>Math.Round(Score(lead)-Score(j),9);
                        double Preference(int j)=>Rhythm(j)-100*Math.Max(0,Gap(j)-.02);
                        bool complementary=options.Count>0;
                        if(!complementary){
                            // Allow a second approach when both boards win the same scenarios.
                            options=diverse.Where(j=>Gap(j)<=.05 && Score(j)>0
                                && Explain(j).Count>0)
                                .OrderByDescending(Preference).ThenByDescending(j=>Score(j))
                                .ThenByDescending(j=>Explain(j).Any(t=>t.Contains("吸血")||t.Contains("挂藤")||t.Contains("困仙")))
                                .ThenBy(j=>Speed(j)).ToList();
                        }
                        if(audit)selectionAudit=ranked.Select(j=>new {
                            eval[j].cards,runeSlots=eval[j].slots,score=Score(j),gain=Training(j),speed=Speed(j),damage=Damage(j),
                            extra=Score(j,lead),tags=Explain(j),different=diverse.Contains(j),rhythm=Rhythm(j),gap=Gap(j),preference=Preference(j),
                            cutoff,early=At(eval[j],2),d=At(eval[j],cutoff),d1=At(eval[j],cutoff+1),d2=At(eval[j],cutoff+2),
                            follow1=Tail(eval[j],1),follow2=Tail(eval[j],2),race=eval[j]==best[0],
                            kills=columns.Select(c=>c.Item3[j]).ToArray(),
                            reason=j==lead?"primary":!diverse.Contains(j)?"same-path":options.Count>0 && j==options[0]?
                                (complementary?"coverage":"tactics"):options.Contains(j)?"lower-rank":complementary?"coverage-gate":"strength-or-tag"
                        }).ToArray();
                        if(options.Count>0){
                            int j=options[0];
                            alternate=eval[j];
                            stages["altOnly"]=columns.Count(c=>c.Item3[lead]==0 && c.Item3[j]>0);
                            alternateReason=complementary?"coverage":"tactics";
                            alternateTags=null;
                        }

                    }
                    // 应战原序: opponent keeps the last public order (group 0),
                    // with +1/upgrade and +2 additions only; do not count the
                    // counter-reordered group (group 1) in this ranking.
                    double OriginalScore(int i)=>Math.Round(columns.Where(c=>kind95[c.Item3]<=3 && c.Item3[i]>0).Sum(c=>Rate(c.Item1,c.Item3)),9);
                    double OriginalSpeed(int i)=>Math.Round(columns.Where(c=>kind95[c.Item3]<=3).Sum(c=>Rate(c.Item1,c.Item3)*c.Item3[i]),9);
                    double OriginalDamage(int i)=>Math.Round(columns.Where(c=>kind95[c.Item3]<=3).Sum(c=>Rate(c.Item1,c.Item3)*c.Item4[i]),9);
                    var originalRanked=indices.OrderByDescending(j=>OriginalScore(j)).ThenByDescending(j=>!scoreTiPo?0:Training(j,0)).ThenBy(j=>OriginalSpeed(j)).ThenByDescending(j=>OriginalDamage(j)).ToList();
                    int originalLead=originalRanked[0];
                    if(OriginalScore(originalLead)>0)originalBest=eval[originalLead];
                    // 强敌预案：首要目标是覆盖“拆招”组（求解器站在对手一侧
                    // 重新搜出的针对我方的应对摆法），同覆盖再看综合推荐。
                    double CounterScore(int i)=>Math.Round(columns.Where(c=>c.Item1==1 && c.Item3[i]>0).Sum(c=>Rate(c.Item1,c.Item3)),9);
                    double CounterSpeed(int i)=>Math.Round(columns.Where(c=>c.Item1==1).Sum(c=>Rate(c.Item1,c.Item3)*c.Item3[i]),9);
                    double CounterDamage(int i)=>Math.Round(columns.Where(c=>c.Item1==1).Sum(c=>Rate(c.Item1,c.Item3)*c.Item4[i]),9);
                    var masterRanked=indices.OrderByDescending(j=>CounterScore(j)).ThenByDescending(j=>Score(j))
                        .ThenByDescending(j=>!scoreTiPo?0:Training(j,1)).ThenBy(j=>CounterSpeed(j)).ThenByDescending(j=>CounterDamage(j)).ToList();
                    int masterLead=masterRanked[0];
                    masterCoverage=CounterScore(masterLead);
                    if(CounterScore(masterLead)>0)masterBest=eval[masterLead];
                    // V82: retain the four V81 choices before filling. Only execute after search ends.
                    var finalPlans=eval.ToArray();
                    var finalColumns=columns.ToArray();
                    var basePlans=new[]{primary,alternate,originalBest,masterBest};
                    var roleO=originalRanked.Where(j=>OriginalScore(j)>0).ToList();
                    var roleM=masterRanked.Where(j=>CounterScore(j)>0).ToList();
                    var roleA=ranked.Where(j=>Score(j)>0).ToList();

                    fillCoverage=()=>{
                        if(primary==null || !ReferenceEquals(basePlans[0],primary))return;
                        var chosen=new List<int>();
                        var filled=(Plan[])basePlans.Clone();
                        var prior=new List<object>();
                        var changes82=new List<object>();
                        for(int slot=0;slot<4;slot++){
                            var pick=basePlans[slot];
                            if(pick==null)continue;
                            if(slot!=3 || !basePlans.Take(3).Any(x=>x!=null && x.cards.SequenceEqual(pick.cards)))
                                prior.Add(new {i=slot,pick.cards,runeSlots=pick.slots,pick.handAfter,pick.synthesized});
                            int ix=Array.IndexOf(finalPlans,pick);
                            if(ix<0)return;
                            if(chosen.Any(j=>SameBoard82(finalPlans[j],pick)))filled[slot]=null;
                            else chosen.Add(ix);
                        }
                        double Added(int j)=>Math.Round(finalColumns.Where(c=>c.Item3[j]>0 &&
                            !chosen.Any(old=>c.Item3[old]>0)).Sum(c=>Rate(c.Item1,c.Item3)),9);
                        // Preserve each specialist's eligibility and use its native order for ties.
                        for(int slot=1;slot<4;slot++){
                            if(filled[slot]!=null)continue;
                            var order=slot==1?roleA:slot==2?roleO:roleM;
                            var free=order.Where(j=>!chosen.Any(old=>SameBoard82(finalPlans[j],finalPlans[old])))
                                .OrderByDescending(Added).ToList();
                            if(free.Count==0)continue;
                            int next=free[0];
                            double extra82=Added(next);
                            filled[slot]=finalPlans[next];
                            changes82.Add(new {slot,extra82,rank=ranked.IndexOf(next)+1});
                            chosen.Add(next);
                            if(slot==1){
                                alternateTags=null;
                                alternateReason=extra82>0?"补充覆盖":"不同牌序";
                            }
                            if(slot==3)masterCoverage=Math.Round(finalColumns.Where(c=>c.Item1==1 && c.Item3[next]>0).Sum(c=>Rate(c.Item1,c.Item3)),9);
                        }
                        coverage82Applied=true;alternate=filled[1];originalBest=filled[2];masterBest=filled[3];
                        if(audit)coverage82=new {prior,changes82};
                        // Only describe the final pair, including any coverage replacement.
                        int alt87=Array.IndexOf(finalPlans,alternate);
                        if(alt87>=0 && !sandbagOnly){
                            try{
                                var boards=boards87.Select(b=>((System.Collections.IEnumerable)b).Cast<object>()
                                    .Select(id=>Convert.ToInt32(id)).ToArray()).ToArray();
                                alternateTags=Bet87.Describe(boards,
                                    finalColumns.Select(c=>(c.Item3[alt87]>0?1:0)-(c.Item3[lead]>0?1:0)).ToArray(),
                                    ControlName,(index,slot)=>{
                                        var a=columns88[index][lead];var b=columns88[index][alt87];
                                        return a!=null && b!=null && slot<a.Length && slot<b.Length && a[slot]==b[slot]?a[slot]:0;
                                    });
                                explain90.Start();
                                try{
                                    var pairs=columns90.Select((row,i)=>new Tags90.Pair{board=boards[i],
                                        a=traces90[row[lead]],b=traces90[row[alt87]],
                                        delta=(finalColumns[i].Item3[alt87]>0?1:0)-(finalColumns[i].Item3[lead]>0?1:0)});
                                    var display=Tags90.Describe(pairs,BattleCards,alternateTags,finalPlans[lead].cards.Select(x=>Convert.ToInt32(x)).ToArray());
                                    if(display.Length>0)alternateTags=display;
                                }catch(Exception){tagError90=true;}finally{explain90.Stop();}
                            }catch(Exception){
                                // A missing display field must not invalidate any selected plan.
                                alternateTags=new string[0];
                            }
                        }
                    };
                    fillCoverage?.Invoke();fillCoverage=null;
                    static int WeightedMedian(List<Tuple<int,double>> values){
                        var valid=values
                            .Where(x=>x.Item1>0 && x.Item2>0)
                            .OrderBy(x=>x.Item1)
                            .ToList();
                        if(valid.Count==0)return 0;
                        double total=valid.Sum(x=>x.Item2);
                        double acc=0;
                        foreach(var x in valid){
                            acc+=x.Item2;
                            if(acc>=total*0.5-1e-12)return x.Item1;
                        }
                        return valid[valid.Count-1].Item1;
                    }
                    // Resolve display-only evidence after all search passes, never feed it into selection.
                    labelReview=()=>{
                        Tags90.Timing mainTiming=null;
                        var orig=Enumerable.Range(0,columns.Count).Where(z=>columns[z].Item1==0).ToArray();
                        var single=BattleMode.First(mode)||BattleMode.Last(mode);
                        foreach(var plan in new[]{primary,alternate,originalBest,masterBest,best[0]}.Where(x=>x!=null).Distinct()){
                            int j=eval.IndexOf(plan);
                            if(j<0 || !historyInfo.TryGetValue(plan,out var info))continue;
                            info["weightedWin"]=Score(j);
                            info["checked"]=columns.Count;
                            var labels=new List<string>();hints[plan]=labels;
                            var timing=new Tags90.Timing();
                            var endMoves=new List<Tuple<int,double>>();
                            var originalEndMoves=new List<Tuple<int,double>>();
                            for(int z=0;z<columns.Count;z++){
                                var h95=columns90[z][j];var c95=columns[z];
                                double w95=Rate(c95.Item1,c95.Item3)/(single?1:2);
                                if(!BattleMode.Last(mode)){
                                    timing.Add(h95.first,w95,ControlName);
                                    endMoves.Add(Tuple.Create(h95.first.endMove,w95));
                                    if(c95.Item1==0)originalEndMoves.Add(Tuple.Create(h95.first.endMove,w95));
                                }
                                if(!BattleMode.First(mode)){
                                    timing.Add(h95.last,w95,ControlName);
                                    endMoves.Add(Tuple.Create(h95.last.endMove,w95));
                                    if(c95.Item1==0)originalEndMoves.Add(Tuple.Create(h95.last.endMove,w95));
                                }
                            }
                            info["expectedEndMove"]=WeightedMedian(endMoves);
                            info["originalEndMove"]=WeightedMedian(originalEndMoves);
                            labels.AddRange(timing.Text(mainTiming));
                            if(plan==primary)mainTiming=timing;
                            var victories95=new int[7];
                            foreach(var c in columns)if(c.Item3[j]>0)victories95[kind95[c.Item3]]++;
                            info["caseWins"]=victories95;info["caseCounts"]=ns;
                            if(plan!=originalBest)continue;
                            var trials=orig.Select(z=>columns90[z][j]).ToArray();
                            bool paired=!single;
                            if(single && orig.Length>0 && !trials.Any(t=>t.Random())){
                                try{
                                    var requests=new List<Obj>();
                                    foreach(int z in orig.Take(16)){
                                        var side=groups[0][0];
                                        var temp=new Obj(Json.GetObject(side,"xianMoTempDatas")??new Obj());
                                        for(int g=0;g<gridIds.Length;g++)temp[N(gridIds[g])]=columns[z].Item2[g];
                                        var reqPair=Json.ParseObject(hrace.PredictCheck(plan,false,null));
                                        reqPair["first"]="both";reqPair["reviewOrder"]="both";
                                        reqPair["foe"]=new Obj(side){["xianMoTempDatas"]=temp};
                                        requests.Add(reqPair);
                                    }
                                    var reply=Call(predict_batch,Json.Serialize(requests));
                                    var pairs=Json.GetArray(reply,"results").Cast<Obj>().Select(row=>Plan.Read(row,plan.cards)).ToArray();
                                    if(pairs.Length==requests.Count && pairs.Select((v,k)=>
                                        (BattleMode.First(mode)?v.first.won:v.last.won)==trials[k].first.won).All(v=>v)){
                                        paired=true;trials=pairs;
                                    }
                                }catch(Exception){info["orderUnavailable"]=true;}
                            }
                            bool random=trials.Any(v=>v.first.random||v.last.random);
                            if(paired && trials.Length>0 && !random){
                                int f=trials.Count(v=>v.first.won),l=trials.Count(v=>v.last.won),n=trials.Length;
                                info["firstWins"]=f;info["lastWins"]=l;info["orderChecks"]=n;
                                string outcome95(int wins)=>wins==n?"胜":wins==0?"负":"看刻纹";
                                orderTags[plan]="先手"+outcome95(f)+"、后手"+outcome95(l)+(n<orig.Length?"（抽验）":"");
                            }else if(random)orderTags[plan]="含随机，胜负不定";
                            else if(trials.Length>0)orderTags[plan]=(BattleMode.First(mode)?"先手":"后手")+(trials.All(v=>v.first.won)?"胜":trials.Any(v=>v.first.won)?"看刻纹":"负");
                        }
                    };
                    for(int i=0;i<eval.Count;i++){
                        var h=columns.Where(c=>c.Item1==0).ToList();
                        int wins=h.Count(c=>c.Item3[i]>0);
                        int[] Record(int[] row){
                            var tests=columns.Where(c=>MatchSlots(c.Item2,row)).ToList();
                            return new[]{tests.Count,tests.Count(c=>c.Item3[i]>0)};
                        }
                        historyInfo[eval[i]]=new Obj{{"round",historyRound},{"outcome",wins==0?"未取胜":wins==h.Count?"可取胜":"视刻纹位置而定"},
                          {"ids",gridIds},{"duelSlots",duel},{"recentSlots",recent},{"duel",Record(duel)},{"recent",Record(recent)}};
                    }
                }
            }catch(OperationCanceledException){throw;}catch(Exception ex){counterError=ex.Message;}

        }
        if(historyRound>0 && !resumed && clock.ElapsedMilliseconds<budgetMs){
            resumed=true;
            searchUntil=Math.Min(budgetMs*21/30,clock.ElapsedMilliseconds+budgetMs*5/30);
            goto SearchOriginal;
        }

        Mark(stages.ContainsKey("completed")?"ranking":"unreviewed");
        fillCoverage?.Invoke();
        if(!sandbagOnly && labelReview!=null){
            var timer=System.Diagnostics.Stopwatch.StartNew();
            try{labelReview();}catch(Exception){stages["labelError"]=1;}
            stages["labelMs"]=(int)timer.ElapsedMilliseconds;
        }
        return makeView(false);
    }
    static bool LegacyOuterFixedSearch => false;
 }
}
