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
    static NativeOp yxmod_init,solve_start,solve_poll,solve_cancel,predict_start,predict_poll,predict_cancel;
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
        var config=Path.Combine(mod,"data","playadvisor_battle_config.json");
        var effects=Path.Combine(mod,"data","playadvisor_card_effects.json");
        if(!File.Exists(dll)||!File.Exists(config)||!File.Exists(effects)){
            dll=Path.Combine(mod,"native","YxBattleSim.dll");
            config=Path.Combine(mod,"data","battle_config.json");
            effects=Path.Combine(mod,"data","card_effects.json");
        }
        foreach(var file in new[]{dll,config,effects})
            if(!File.Exists(file))throw new FileNotFoundException("求解核缺少 "+Path.GetFileName(file)+"，请更新或重新安装本 MOD");
        var db=Json.ParseObject(File.ReadAllText(config));
        BattleCards=Json.GetObject(db,"card");
        XianMo=Json.GetObject(db,"xianmo");
        XianMoMeta=Json.GetObject(db,"xianmo_meta");
        if(BattleCards==null || BattleCards.Count==0)throw new InvalidDataException("残局求解卡牌配置不兼容");
        Race.SetCardTypes(BattleCards);
        // LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32
        module=LoadLibraryExW(dll,IntPtr.Zero,0x1100);
        if(module==IntPtr.Zero)throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(),"无法加载求解核 "+Path.GetFileName(dll));
        yxmod_init=Bind<NativeOp>("yxmod_init");
        yxmod_free=Bind<NativeFree>("yxmod_free");
        solve_start=Bind<NativeOp>("solve_start");solve_poll=Bind<NativeOp>("solve_poll");solve_cancel=Bind<NativeOp>("solve_cancel");
        predict_start=Bind<NativeOp>("predict_start");predict_poll=Bind<NativeOp>("predict_poll");predict_cancel=Bind<NativeOp>("predict_cancel");
        Call(yxmod_init,Json.Serialize(new {modDir=mod}));
    }
    public static Obj BattleCards {get;private set;}
    public static Obj XianMo {get;private set;}
    public static Obj XianMoMeta {get;private set;}
    static Obj Job(bool search,string data,CancellationToken ct,Action tick=null){
        ct.ThrowIfCancellationRequested();
        var r=Call(search?solve_start:predict_start,data);
        string id=Json.Serialize(new {job=r["job"]});
        var timer=Stopwatch.StartNew();
        while(Json.GetString(r,"state","running")=="running"){
            if(ct.IsCancellationRequested || timer.ElapsedMilliseconds>15000){
                Call(search?solve_cancel:predict_cancel,id);
                ct.ThrowIfCancellationRequested();
                throw new TimeoutException("推演超时");
            }
            r=Call(search?solve_poll:predict_poll,id);
            if(tick!=null)tick();
            if(Json.GetString(r,"state","")=="running")Thread.Sleep(1);
        }
        if(Json.GetString(r,"state","")!="done")throw new Exception(Json.GetString(r,"error","计算未完成"));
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
        if(total<=WorstRuneCheckLimit){
            for(int j=0;j<total;j++)Add(Decode(j));
            return rows;
        }
        foreach(var history in new[]{duel,recent}){
            if(history==null)continue;
            var row=(int[])history.Clone();
            for(int i=0;i<row.Length;i++)if(row[i]<0)row[i]=lows[i];
            Add(row);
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
            // Do not carry another player's hand from the previous round.
            foe["handCards"]=new Items();
            req["historicalDeck"]=true;
            int when=Convert.ToInt32(entry["round"]);
            // Speculative cards belong only to a separate reverse solve.
            // They are cards seen on either of the other two public boards
            // among the latest three, whose name is absent from the last
            // board (so it may be sitting in the opponent's hand).
            if(when==now-1 && rows.Count>=2){
                string Name(int id)=>Json.GetString(Json.GetObject(BattleCards,N(id)),"n",N(id));
                var seen=new HashSet<string>(ids.Where(i=>i>0).Select(Name));
                foreach(var prior in rows.Where(x=>Json.GetNumber(x,"round",0)<when).Take(2)){
                    foreach(object card in Json.GetArray(prior,"cards")??new Items()){
                        int id=Convert.ToInt32(card);
                        if(id<=0 || id==348 || Race.IsSong(id) || !BattleCards.ContainsKey(N(id)) ||
                           !seen.Add(Name(id)))continue;
                        possible.Add(id);
                    }
                }
            }
            return when;
        }
        return 0;
    }
    static List<Obj> Counters(Race race,Plan root,Items possible,CancellationToken ct,Action tick,Func<long> left,out int synthesized,out int handRows){
        synthesized=0;
        handRows=0;
        var source=Json.ParseObject(race.PredictCheck(root,false,null));
        var opp=Json.GetObject(source,"foe");
        var deck=Json.GetArray(opp,"cards");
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
            int accepted=0;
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
                if(extend && !possible.Any(x=>row.Contains(x)))continue;
                int before=result.Count;
                Add(row,hand,extend?"推测牌池":BattleMode.Song(mode)?"针对困仙":"对手拆招");
                if(result.Count>before && ++accepted>=(extend?2:6))break;
            }
        }
        return result;
    }
    static object RunCore(string raw,Obj cmd,CancellationToken ct,Action<string> status,Action<object> partial){
        var packet=Json.ParseObject(raw);
        var req=Json.ParseObject((string)packet["request"]);
        var me=(Obj)req["me"];var foe=(Obj)req["foe"];
        int mode=Convert.ToInt32(cmd["mode"]);
        if(BattleMode.Dream(mode) && (Json.GetString(packet,"foeStatus","")!="matched" ||
            !Json.GetBool(Json.GetObject(Json.GetObject(packet,"effects")??new Obj(),"foe")??new Obj(),"known",false) ||
            !Race.Owned(foe,3007)))throw new Exception("未确认对方持有梦·天音困仙曲");
        bool search=Json.GetBool(cmd,"search",false);
        int hp=Convert.ToInt32(Json.GetNumber(packet,"hp",115)+Json.GetNumber(cmd,"offset",5));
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
        // 原序/拆招固定使用最近一轮的完整快照。模式专用的旧体系牌序
        // (防困/梦困)另外放进 groups[1]，不冒充“历史原序”。
        int historyRound=ChooseHistory(packet,histReq,mode,out var possible,true);
        Obj modeRefReq=null;int modeRefRound=0;
        if(BattleMode.Defense(mode)||BattleMode.Dream(mode)){
            modeRefReq=Json.ParseObject(Json.Serialize(req));
            modeRefRound=ChooseHistory(packet,modeRefReq,mode,out var modePossible);
        }
        bool sandbagOnly=Json.GetString(cmd,"battleKind","game")=="sandbag";
        if(sandbagOnly){historyRound=0;modeRefReq=null;}
        int roundNo=Convert.ToInt32(Json.GetNumber(req,"round",0));
        AddXianMoGrantedCards(foe,roundNo);
        AddXianMoGrantedCards((Obj)histReq["foe"],roundNo);
        AddDaoTuCards(foe,roundNo);
        AddDaoTuCards((Obj)histReq["foe"],roundNo);
        AddDreamUpgradeCards(foe,roundNo);
        AddDreamUpgradeCards((Obj)histReq["foe"],roundNo);
        ApplyXianMoVirtualLastSlot(foe,roundNo);
        ApplyXianMoVirtualLastSlot((Obj)histReq["foe"],roundNo);
        if(modeRefReq!=null){
            var modeRefFoe=(Obj)modeRefReq["foe"];
            AddXianMoGrantedCards(modeRefFoe,roundNo);
            AddDaoTuCards(modeRefFoe,roundNo);
            AddDreamUpgradeCards(modeRefFoe,roundNo);
            ApplyXianMoVirtualLastSlot(modeRefFoe,roundNo);
        }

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
        // With usable history: 5s seed search, 3s counters, 2s singles, 4s pairs,
        // 2s replies, 5s continue search, then 9s final review.
        long searchUntil=historyRound>0?budgetMs*5/30:budgetMs;
        long reverseUntil=budgetMs*8/30,singleUntil=budgetMs*10/30,counterUntil=budgetMs*14/30,reviewUntil=budgetMs*16/30;
        Plan primary=null,alternate=null,originalBest=null,masterBest=null;
        double masterCoverage=0;
        object selectionAudit=null;string alternateReason=null;string[] alternateTags=null;
        int[] sampleCounts=new int[4];
        var historyInfo=new Dictionary<Plan,Obj>();

        var histAltSides=new Dictionary<Plan,List<Obj>>();
        string counterError=null;
        // Eligible for a cutoff-damage tier: a predicted plan that survived the
        // DLL 大还丹 test.  Killing is tracked separately by Both(h).
        bool Eligible(Plan p,int tier,int h)=>p.EligibleAt(h,tier==0 && fastest<=10);
        int round=0;
        long nativeEvaluated=0;

        string current=Json.Serialize(req);
        var anchor=new Race(current,mode,rules,moves);
        anchor.Options(scoreTiPo,turns);
        var free=Enumerable.Range(0,anchor.board.Count).Where(i=>anchor.FixedAt(i)==0).ToArray();
        bool locked=free.Length!=anchor.board.Count;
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
                var p=picks[i];if(p==null)continue;
                if(i>=3 && !sb){
                    bool duplicate=false;
                    for(int k=0;k<i;k++)if(picks[k]!=null && picks[k].cards.SequenceEqual(p.cards)){duplicate=true;break;}
                    if(duplicate)continue;
                }
                // Sandbag tiers are evaluated at their cutoff (fastest, +1, +2),
                // not at the selected plan's own kill turn. The old UI showed
                // this cutoff explicitly as 4动/5动 even when the plan could kill earlier.
                int h=sb?(viewFastest<=10?Math.Min(10,viewFastest+i):10):(p.Both(10)?p.Deadline():10);
                historyInfo.TryGetValue(p,out var histInfo);
                plans.Add(new {i,h,hFallback=fallback,p.cards,history=histInfo,runeSlots=p.slots,trained=p.trainingRank<int.MaxValue,
                    synthesized=p.synthesized,
                    tacticTags=i==1?alternateTags:null,reason=i==1?alternateReason:null,
                    sameAsPrimary=i==2 && primary!=null && p.cards.SequenceEqual(primary.cards),
                    lethal=p.Both(h),kill=p.Deadline(),damage=p.pills.Floor(h),cut=p.pills.Short(h),
                    random=p.Random()||p.pills.Random(),
                    first=HitData(p.pills.first,h),last=HitData(p.pills.last,h)});
            }
            object embeddedSandbag=null;
            if(!sb && !partialView && sandbagBest!=null)embeddedSandbag=makeView(false,null,true);
            return new {plans,selectionAudit,origin=historyRound,counterError,reviewed,historyRounds,historySeeds,warmChecks,replySearches,possibleCount=possible.Count,counterSynth,counterHandRows,synthCount=pool.Count(p=>p.synthesized),count=preview==null?pool.Count:1,fastest=start,noKill=fallback,sampleCounts,failedBatches,checks,reusedChecks,training,sandbagOnly=sb,sandbag=embeddedSandbag,masterCoverage,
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
                        if(Eligible(p,i,h) && p.BetterAt(best[i],h))best[i]=p;
                    }
                }
            }else{
                // No kill within 10: one explicit '10-move highest verified damage' pick.
                for(int e=0;e<pool.Count;e++){
                    var p=pool[e];
                    if(Eligible(p,0,10) && p.BetterAt(best[0],10,false))best[0]=p;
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
                    if(p.trainingRank<prior.trainingRank)prior.trainingRank=p.trainingRank;
                    continue;
                }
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
        int target=16;
        Race hrace=null;
        List<Obj>[] groups=null;
        Obj source=null;
        SearchOriginal:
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
            int solveMs=round==0?0:(int)Math.Min(4000,Math.Max(400,remaining/3));
            bool stopped=false;
            for(int b=0;b<batches;b++){
                if(round>0 && clock.ElapsedMilliseconds+solveMs+150>searchUntil){stopped=true;break;}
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
                var solveReply=Job(true,rawSolve,ct,maybePartial);
                nativeEvaluated+=Convert.ToInt64(Json.GetNumber(solveReply,"evaluated",0));
                if(Json.GetBool(solveReply,"exhaustive",false))provedExhaustive=true;
                r.Accept(solveReply);
                maybePartial();
            }
            // Finish both checks for small batches before the reserve starts.
            // A 600-board first pass can otherwise consume the entire window.
            if(!stopped && round>0 && gridIds.Length>0 && r.candidates.Count>24){
                var all=r.candidates;
                for(int start=0;start<all.Count && !stopped;start+=24){
                    var part=new Race(Json.Serialize(req),mode,rules,moves);
                    part.Options(scoreTiPo,turns);
                    part.candidates.Clear();
                    part.candidates.AddRange(all.GetRange(start,Math.Min(24,all.Count-start)));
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
                    if(Eligible(p,i,h) && p.BetterAtDamage(sandbagBest[i],h))sandbagBest[i]=p;
                }
            }
        }else{
            for(int e=0;e<pool.Count;e++){
                var p=pool[e];
                if(Eligible(p,0,10) && p.BetterAtDamage(sandbagBest[0],10))sandbagBest[0]=p;
            }
        }
        if(historyRound>0 && best[0]!=null && clock.ElapsedMilliseconds<budgetMs){
            if(!historyStageDone){
                historyStageDone=true;
            hrace=new Race(Json.Serialize(histReq),mode,rules,moves);
            hrace.Options(scoreTiPo,turns);
            // Freeze targets. harvest() may replace any of the three sandbox winners.
            var roots=best.Where(p=>p!=null).Distinct().ToList();
            status("历史反求");
            for(int ri=0;ri<roots.Count;ri++){
                long now=clock.ElapsedMilliseconds;
                if(now+180>=reverseUntil)break;
                long end=now+(reverseUntil-now)/(roots.Count-ri);
                try{
                    int synthOne=0,handRowsOne=0;
                    var list=Counters(hrace,roots[ri],possible,ct,maybePartial,()=>end-clock.ElapsedMilliseconds,out synthOne,out handRowsOne);
                    counterSynth+=synthOne;counterHandRows+=handRowsOne;
                    if(list.Count>0)histAltSides[roots[ri]]=list;
                }catch(OperationCanceledException){throw;}
                catch(Exception ex){counterError=ex.Message;}
            }
            groups=new[]{new List<Obj>{(Obj)histReq["foe"]},new List<Obj>(),new List<Obj>(),new List<Obj>()};
            var seenSides=new HashSet<string>{SideKey(groups[0][0])};
            if(modeRefReq!=null && modeRefRound!=historyRound){
                var modeRefSide=(Obj)modeRefReq["foe"];
                if(seenSides.Add(SideKey(modeRefSide)))groups[1].Add(modeRefSide);
            }
            for(int k=0;k<8;k++)foreach(var p in roots){
                if(!histAltSides.TryGetValue(p,out var list)||k>=list.Count)continue;
                var s=(Obj)list[k]["side"];
                if(seenSides.Add(SideKey(s)))groups[1].Add(s);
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
            var probeInput=Json.ParseObject(hrace.PredictCheck(roots[0],false,null));
            var risks=new Dictionary<Obj,int>();
            int Threat(Obj s){
                if(risks.TryGetValue(s,out int prior))return prior;
                probeInput["foe"]=s;
                var hit=Plan.Read(Job(false,Json.Serialize(probeInput),ct,maybePartial),roots[0].cards);
                int Risk(Hit h)=>h.won?h.moves:100-Math.Min(10,h.moves);
                return risks[s]=BattleMode.First(mode)?Risk(hit.first):BattleMode.Last(mode)?Risk(hit.last):Math.Max(Risk(hit.first),Risk(hit.last));
            }
            void Probe(int group,IEnumerable<Obj> options,long until){
                Obj danger=null;int max=-1;
                foreach(var s in options){
                    if(clock.ElapsedMilliseconds>=until)break;
                    if(!seenSides.Add(SideKey(s)))continue;
                    int risk=Threat(s);
                    if(risk>max){danger=s;max=risk;}
                }
                if(danger!=null)groups[group].Add(danger);
            }
            IEnumerable<Obj> Changes(int a,int b){
                foreach(int i in inserts)foreach(int j in b==0?new[]{-1}:inserts){
                    if(i==j||Convert.ToInt32(board[i])==a || (j>=0&&(Convert.ToInt32(board[j])==b || (a==b&&i>j))))continue;
                    var row=new Items(board);var hand=new Items();
                    if(Convert.ToInt32(row[i])>0)hand.Add(row[i]);row[i]=a;
                    if(j>=0){if(Convert.ToInt32(row[j])>0)hand.Add(row[j]);row[j]=b;}
                    yield return new Obj(source){["cards"]=row,["handCards"]=hand};
                }
            }
            try{
                status("推演新增牌与升级");
                foreach(int i in inserts){
                    int id=Convert.ToInt32(board[i]),b=BaseId(id);
                    if(b==0||id-b>=20000||BaseId(id+10000)!=b)continue;
                    var row=new Items(board);row[i]=id+10000;
                    Probe(2,new[]{new Obj(source){["cards"]=row}},singleUntil);
                }
                foreach(int a in types)Probe(2,Changes(a,0),singleUntil);
                var rng=new Random(42);
                var pairs=types.SelectMany((a,i)=>types.Skip(i).Select(b=>new{a,b})).OrderBy(_=>rng.Next());
                foreach(var pair in pairs){
                    if(clock.ElapsedMilliseconds>=counterUntil)break;
                    Probe(3,Changes(pair.a,pair.b).OrderBy(_=>rng.Next()).Take(6),counterUntil);
                }
                foreach(var g in groups){
                    foreach(var s in g){if(clock.ElapsedMilliseconds>=counterUntil)break;Threat(s);}
                    g.Sort((x,y)=>(risks.TryGetValue(y,out int ry)?ry:-1).CompareTo(risks.TryGetValue(x,out int rx)?rx:-1));
                }
            }catch(OperationCanceledException){throw;}catch(Exception ex){counterError=ex.Message;}
            var replies=groups.Where(g=>g.Count>0).Select(g=>g[0]).ToList();
            var grids=new Dictionary<string,Obj>();
            if(groups[1].Count>1)replies.Add(groups[1][1]);
            var priority=new List<List<Items>>();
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
            eval=best.Where(p=>p!=null).Distinct().ToList();
            priority.Add(seeds);
            for(int i=0;i<12 && eval.Count<target;i++)foreach(var batch in priority){
                if(i>=batch.Count||eval.Count>=target)continue;
                if(poolKeys.TryGetValue(string.Join(",",batch[i]),out var q) && !eval.Contains(q))eval.Add(q);
            }
            foreach(var p in pool.OrderByDescending(x=>x.pills.Floor(Math.Min(10,fastest+1)))){
                if(eval.Count>=target)break;
                if(!eval.Contains(p))eval.Add(p);
            }
            // A solve may recommend a different own rune. Replay both baselines before admission.
            foreach(var p in eval.ToArray()){
                if(clock.ElapsedMilliseconds>=reviewUntil||eval.Count>=21)break;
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
                    if(alt.valid&&alt.pills.valid)eval.Add(alt);
                }catch(OperationCanceledException){throw;}catch(Exception ex){counterError=ex.Message;}
            }
                if(!resumed){
                    resumed=true;
                    searchUntil=Math.Min(budgetMs*21/30,clock.ElapsedMilliseconds+budgetMs*5/30);
                    goto SearchOriginal;
                }
            }
            status("综合验算");
            var inputs=eval.Select(p=>Json.ParseObject(hrace.PredictCheck(p,false,null))).ToList();
                    var counts=new int[4];var weights=new[]{35,25,25,15};
            var columns=new List<Tuple<int,int[],int[],int[]>>();
            try{
                var samples=RuneSamples(hrace,gridIds,history,out int perSide,out int[] duel,out int[] recent);
                // Interleave categories. Complete the historical board first, then rotate slots.
                IEnumerable<Tuple<int,Obj,int[]>> Schedule(){
                    foreach(var slot in samples)yield return Tuple.Create(0,source,slot);
                    for(int n=0;n<groups.Max(g=>g.Count)*samples.Count;n++)
                        for(int k=1;k<4;k++){
                            var g=groups[k];if(n>=g.Count*samples.Count)continue;
                            int j=n%g.Count;
                            yield return Tuple.Create(k,g[j],samples[(j+n/g.Count)%samples.Count]);
                        }
                }
                foreach(var col in Schedule()){
                    if(clock.ElapsedMilliseconds>=budgetMs)break;
                    var temp=new Obj(Json.GetObject(col.Item2,"xianMoTempDatas")??new Obj());
                    for(int j=0;j<gridIds.Length;j++)temp[N(gridIds[j])]=col.Item3[j];
                    var opponent=new Obj(col.Item2){["xianMoTempDatas"]=temp};
                    var kills=new int[eval.Count];var damages=new int[eval.Count];bool done=true;
                    for(int j=0;j<eval.Count;j++){
                        if(clock.ElapsedMilliseconds>=budgetMs){done=false;break;}
                        var p=eval[j];var q=inputs[j];q["foe"]=opponent;
                        var hit=Plan.Read(Job(false,Json.Serialize(q),ct,maybePartial),p.cards);
                        hit.mode=mode;hit.valid=hrace.CheckRules(hit,p);
                        bool won=hit.WonBoth();
                        kills[j]=won?(hit.Both(10)?hit.Deadline():11):0;
                        damages[j]=won?hit.Floor(10):0;
                    }
                    if(!done)break;
                    counts[col.Item1]++;columns.Add(Tuple.Create(col.Item1,col.Item3,kills,damages));
                }
                if(columns.Count>0){
                    reviewed=eval.Count;sampleCounts=counts;
                    double mass=Enumerable.Range(0,4).Where(k=>counts[k]>0).Sum(k=>weights[k]);
                    double W(int k)=>weights[k]/mass/counts[k];
                    double Score(int i,int skip=-1)=>Math.Round(columns.Where(c=>c.Item3[i]>0&&(skip<0||c.Item3[skip]==0)).Sum(c=>W(c.Item1)),9);
                    double Speed(int i)=>Math.Round(columns.Sum(c=>W(c.Item1)*c.Item3[i]),9);
                    double Damage(int i)=>Math.Round(columns.Sum(c=>W(c.Item1)*c.Item4[i]),9);
                    var indices=Enumerable.Range(0,eval.Count).ToList();
                    var ranked=indices.OrderByDescending(j=>Score(j)).ThenBy(j=>eval[j].trainingRank).ThenBy(j=>Speed(j)).ThenByDescending(j=>Damage(j)).ToList();
                    int lead=ranked[0];
                    if(Score(lead)>0){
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
                        if(Json.GetBool(cmd,"auditChoices",false))
                            selectionAudit=ranked.Select(j=>new {eval[j].cards,score=Score(j),extra=Score(j,lead),tags=Explain(j),different=diverse.Contains(j)}).ToArray();
                        bool complementary=options.Count>0;
                        if(!complementary){
                            // Allow a second approach when both boards win the same scenarios.
                            options=diverse.Where(j=>Score(j)>=Math.Max(Score(lead)-.05,Score(lead)*.90)
                                && Explain(j).Count>0)
                                .OrderByDescending(j=>Explain(j).Any(t=>t.Contains("吸血")||t.Contains("挂藤")||t.Contains("困仙")))
                                .ThenByDescending(j=>Score(j)).ThenBy(j=>Speed(j)).ToList();
                        }
                        if(options.Count>0){
                            int j=options[0];
                            alternate=eval[j];
                            var tags=Explain(j);
                            if(complementary){
                                var rescued=columns.Where(c=>c.Item3[lead]==0 && c.Item3[j]>0).ToList();
                                // Only attribute a reversal to a rune on the same public board.
                                var flips=rescued.Where(c=>c.Item1==0).ToList();
                                if(gridIds.Length==1 && flips.Count>0 && columns.Any(c=>c.Item1==0 && c.Item3[lead]>0)){
                                    var positions=flips.Select(c=>c.Item2[0]+1).Distinct().OrderBy(x=>x).ToArray();
                                    string rune=EffectNames.Get(gridIds[0]).Replace("刻纹","");
                                    if(positions.Length<=3)tags.Insert(0,"应对第"+string.Join("、",positions)+"格"+rune);
                                }
                                if(tags.Count==0){
                                    int k=rescued.GroupBy(c=>c.Item1).OrderByDescending(g=>g.Count()*W(g.Key)).First().Key;
                                    tags.Add(new[]{"补赢上轮牌组","补赢对手变阵","补赢新增或升级牌组","补赢新增两张牌组"}[k]);
                                }
                            }
                            alternateReason=complementary?"coverage":"tactics";
                            alternateTags=tags.Take(2).ToArray();
                        }

                    }
                    // 应战原序: opponent keeps the last public order (group 0),
                    // with +1/upgrade and +2 additions only; do not count the
                    // counter-reordered group (group 1) in this ranking.
                    double OriginalScore(int i)=>Math.Round(columns.Where(c=>c.Item1!=1 && c.Item3[i]>0).Sum(c=>W(c.Item1)),9);
                    double OriginalSpeed(int i)=>Math.Round(columns.Where(c=>c.Item1!=1).Sum(c=>W(c.Item1)*c.Item3[i]),9);
                    double OriginalDamage(int i)=>Math.Round(columns.Where(c=>c.Item1!=1).Sum(c=>W(c.Item1)*c.Item4[i]),9);
                    var originalRanked=indices.OrderByDescending(j=>OriginalScore(j)).ThenBy(j=>eval[j].trainingRank).ThenBy(j=>OriginalSpeed(j)).ThenByDescending(j=>OriginalDamage(j)).ToList();
                    int originalLead=originalRanked[0];
                    if(OriginalScore(originalLead)>0)originalBest=eval[originalLead];
                    // 强敌预案：首要目标是覆盖“拆招”组（求解器站在对手一侧
                    // 重新搜出的针对我方的应对摆法），同覆盖再看综合推荐。
                    double CounterScore(int i)=>Math.Round(columns.Where(c=>c.Item1==1 && c.Item3[i]>0).Sum(c=>W(c.Item1)),9);
                    double CounterSpeed(int i)=>Math.Round(columns.Where(c=>c.Item1==1).Sum(c=>W(c.Item1)*c.Item3[i]),9);
                    double CounterDamage(int i)=>Math.Round(columns.Where(c=>c.Item1==1).Sum(c=>W(c.Item1)*c.Item4[i]),9);
                    var masterRanked=indices.OrderByDescending(j=>CounterScore(j)).ThenByDescending(j=>Score(j))
                        .ThenBy(j=>eval[j].trainingRank).ThenBy(j=>CounterSpeed(j)).ThenByDescending(j=>CounterDamage(j)).ToList();
                    int masterLead=masterRanked[0];
                    masterCoverage=CounterScore(masterLead);
                    if(CounterScore(masterLead)>0)masterBest=eval[masterLead];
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

        return makeView(false);
    }
 }
}
