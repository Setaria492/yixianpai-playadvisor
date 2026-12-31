using System;
using System.Collections.Generic;
using Yx.Shared;
using Obj=System.Collections.Generic.Dictionary<string,object>;
using Items=System.Collections.Generic.List<object>;
using static DamageProbe.Prediction;

namespace DamageProbe {
 public sealed class Hit {
    public int moves,turn,endMove,hp=0,lifeLoss=0,tiPoGain;
    public readonly List<int> runeTurns=new List<int>();
    public readonly List<int> originalSlots=new List<int>();
    public readonly List<int> physique=new List<int>();
    public bool lethal,random,won;
    public readonly List<int> dealt=new List<int>();
    public readonly List<int> played=new List<int>();
    public readonly List<int> playedAt=new List<int>();
    public int CountAt(int move,int id){
        int count=0;
        for(int i=0;i<played.Count;i++)if(playedAt[i]==move && played[i]==id)count++;
        return count;
    }
    public readonly int[] cumulative=new int[11];
    public int Damage(int horizon){return cumulative[Math.Min(moves,horizon)];}
    public static Hit Read(Obj r){
        var hit=new Hit();
        hit.tiPoGain=(int)Json.GetNumber(r,"tiPoGain",0);
        hit.random=Json.GetBool(r,"random",false);
        var steps=Json.GetArray(r,"steps");
        if(steps==null)throw new Exception("缺少逐动记录");
        bool ours=false,down=false;int lastTurn=-1;
        for(int i=0;i<steps.Count;i++){
            var s=(Obj)steps[i];
            bool left=Json.GetString(s,"actor","")=="L";
            int id=(int)Json.GetNumber(s,"card",-1);
            if(left){
                int turn=(int)Json.GetNumber(s,"turn",0);
                // A subtotal alone is an empty turn. Chases share the same native turn.
                if(hit.moves==0 || turn!=lastTurn){
                    if(hit.moves==10)break;
                    lastTurn=turn;hit.moves++;
                    hit.cumulative[hit.moves]=hit.cumulative[hit.moves-1];
                }
                var runes=Json.GetArray(s,"runes");
                if(runes!=null)foreach(var rune in runes)hit.runeTurns.Add(Convert.ToInt32(rune)*100+hit.moves);
                if(id!=-1){
                    hit.originalSlots.Add((int)Json.GetNumber(s,"slot",-1));
                    hit.physique.Add((int)Json.GetNumber(s,"tiPo",0));
                    hit.dealt.Add((int)Json.GetNumber(s,"damage",0));hit.played.Add(id);hit.playedAt.Add(hit.moves);
                    hit.cumulative[hit.moves]+=(int)Json.GetNumber(s,"damage",0);
                }
            }
            hit.hp=(int)Json.GetNumber(s,"foeHp",0);
            if(hit.hp<=0 && !down){
                ours=left && hit.moves>0;
                hit.turn=(int)Json.GetNumber(s,"turn",0);
            }
            down=hit.hp<=0;
            if(!down)ours=false;
        }
        // Full-battle action turns for both sides. Re-actions on one turn and
        // empty turns are counted once per actor; this pass is not cut at 10.
        var leftTurns=new HashSet<int>();
        var rightTurns=new HashSet<int>();
        for(int i=0;i<steps.Count;i++){
            var s=(Obj)steps[i];
            int turn=(int)Json.GetNumber(s,"turn",0);
            if(turn<=0)continue;
            string actor=Json.GetString(s,"actor","");
            if(actor=="L")leftTurns.Add(turn);
            else if(actor=="R")rightTurns.Add(turn);
        }
        hit.endMove=Math.Max(leftTurns.Count,rightTurns.Count);
        hit.won=Json.GetString(r,"winner","")=="L";
        hit.lethal=ours && hit.won;
        // life.loss describes the loser's 命元 loss; on our win it is 0 for us.
        var life=Json.GetObject(r,"life")??new Obj();
        hit.lifeLoss=hit.won?0:(int)Json.GetNumber(life,"loss",0);
        return hit;
    }
    public string Status(){
        return (lethal?N(moves)+"动":"未出杀")+" 余血"+N(hp)+(random?" 随机":"");
    }
 }
 // UI and cache key: scenario + 4 * order (both, me first, foe first).
 public static class BattleMode {
    public const int Count=12;
    public static bool Defense(int key)=>key%4==1;
    public static bool Song(int key)=>key%4==2;
    public static bool Dream(int key)=>key%4==3;
    public static bool First(int key)=>key/4==1;
    public static bool Last(int key)=>key/4==2;
    public static string NativeOrder(int key,bool reverse=false){
        if(First(key))return reverse?"foe":"me";
        if(Last(key))return reverse?"me":"foe";
        return "both";
    }
 }
 public sealed class Plan {
    public Items cards;
    // Set for a verified plan.  Normally this is pool minus cards; after a
    // synthesis it is the solver's remainingHand instead.
    public Items handAfter;
    public bool synthesized;
    public Hit first,last;
    public Plan pills;
    public Obj slots=new Obj();
    public int trainingRank=int.MaxValue;
    public bool valid=true;
    public int mode;
    public int Gain()=>BattleMode.First(mode)?first.tiPoGain:BattleMode.Last(mode)?last.tiPoGain:Math.Min(first.tiPoGain,last.tiPoGain);
    public int Deadline(){return BattleMode.First(mode)?first.moves:BattleMode.Last(mode)?last.moves:Math.Max(first.moves,last.moves);}
    public bool Both(int h){return valid && (BattleMode.Last(mode) || first.lethal) && (BattleMode.First(mode) || last.lethal) && Deadline()<=h;}
    public int Floor(int h){return BattleMode.First(mode)?first.Damage(h):BattleMode.Last(mode)?last.Damage(h):Math.Min(first.Damage(h),last.Damage(h));}
    public bool Random(){return (!BattleMode.Last(mode) && first.random) || (!BattleMode.First(mode) && last.random);}
    public bool Short(int h){return (!BattleMode.Last(mode) && first.moves<h) || (!BattleMode.First(mode) && last.moves<h);}
    public bool Better(Plan other,int h){
        if(!Both(h))return false;
        if(other==null)return true;
        if(trainingRank!=other.trainingRank)return trainingRank<other.trainingRank;
        int damage=pills.Floor(h),old=other.pills.Floor(h);
        if(damage!=old)return damage>old;
        if(Floor(h)!=other.Floor(h))return Floor(h)>other.Floor(h);
        return Deadline()<other.Deadline();
    }
    public int Holes(){int n=0;foreach(object x in cards)if(Convert.ToInt32(x)==0)n++;return n;}
    public int Effective(int horizon,int initial,int cap){
        int Delta(Hit hit){
            int value=initial;
            for(int i=0;i<hit.playedAt.Count&&hit.playedAt[i]<=horizon;i++)value=hit.physique[i];
            return Math.Max(0,Math.Min(cap,value)-initial);
        }
        return BattleMode.First(mode)?Delta(first):BattleMode.Last(mode)?Delta(last):Math.Min(Delta(first),Delta(last));
    }
    public bool EligibleAt(int h,bool mustKill){
        return valid && pills!=null && pills.valid && (!mustKill || Both(h));
    }
    // Rank by the DLL's cumulative damage at the cutoff h.  Unlike Better(…),
    // this does not require a kill: non-lethal plans compete for N+1/N+2 and
    // for the 10-move fallback.  Both(…) remains the separate kill predicate.
    public bool BetterAt(Plan other,int h,bool preferTraining=true){
        if(!valid || pills==null || !pills.valid)return false;
        if(other==null || other.pills==null || !other.pills.valid)return true;
        if(preferTraining && trainingRank!=other.trainingRank)return trainingRank<other.trainingRank;
        int damage=pills.Floor(h),old=other.pills.Floor(h);
        if(damage!=old)return damage>old;
        if(Floor(h)!=other.Floor(h))return Floor(h)>other.Floor(h);
        bool kill=Both(h),otherKill=other.Both(h);
        if(kill!=otherKill)return kill;
        if(Deadline()!=other.Deadline())return Deadline()<other.Deadline();
        return LifeLoss()<other.LifeLoss();
    }
    // Sandbag tiers are damage tiers: training preference only breaks ties.
    // This keeps 慢一动/慢两动 from being taken over by a low-damage 锻体 plan.
    public bool BetterAtDamage(Plan other,int h){
        if(!valid || pills==null || !pills.valid)return false;
        if(other==null || other.pills==null || !other.pills.valid)return true;
        int damage=pills.Floor(h),old=other.pills.Floor(h);
        if(damage!=old)return damage>old;
        if(trainingRank!=other.trainingRank)return trainingRank<other.trainingRank;
        if(Floor(h)!=other.Floor(h))return Floor(h)>other.Floor(h);
        bool kill=Both(h),otherKill=other.Both(h);
        if(kill!=otherKill)return kill;
        if(Deadline()!=other.Deadline())return Deadline()<other.Deadline();
        return LifeLoss()<other.LifeLoss();
    }
    public int LifeLoss(){
        return BattleMode.First(mode)?first.lifeLoss:BattleMode.Last(mode)?last.lifeLoss:Math.Max(first.lifeLoss,last.lifeLoss);
    }
    public bool WonBoth(){return valid && (BattleMode.Last(mode)||first.won)&&(BattleMode.First(mode)||last.won);}
    public static Plan Read(Obj reply,Items board){
        var a=new Plan();a.cards=board;
        var runs=Json.GetArray(reply,"runs");
        if(runs!=null)for(int i=0;i<runs.Count;i++){
            Obj r=(Obj)runs[i];
            if(Json.GetBool(r,"meFirst",false))a.first=Hit.Read(r);
            else a.last=Hit.Read(r);
        }
        if(a.first==null || a.last==null)throw new Exception("缺少先后手对照");
        return a;
    }
 }
 public sealed class Race {
    public Obj request,me;
    public Items board,hand;
    public readonly Items pool=new Items();
    public readonly List<Items> candidates=new List<Items>();
    readonly Dictionary<string,Items> candidateHands=new Dictionary<string,Items>(StringComparer.Ordinal);
    public readonly Plan[] best=new Plan[3];
    public readonly List<Plan> baseline=new List<Plan>();
    public int fastest=11,stage,checks;
    public int batch,at;
    public int limit=2;
    public int failures;
    public static readonly int[] RuneIds={5001,13023,13022,13008,13021,13007,13015,13009,13002,13004,13019,13005,13014,13017};
    public static bool Owned(Obj side,int id){
        var ids=Json.GetArray(side,"xianMoStrategies");
        if(ids!=null)foreach(var x in ids)if(Convert.ToInt32(x)==id)return true;
        return false;
    }
    public bool train;
    readonly Dictionary<int,int> targets=new Dictionary<int,int>();
    readonly Dictionary<int,int> trainingRanks=new Dictionary<int,int>();
    Obj pendingSlots;
    public void Options(bool prefer,Dictionary<int,int> turns){
        var b=Json.GetObject(me,"permanentBuffs")??new Obj();
        train=prefer && (!b.ContainsKey("10024") || Json.GetNumber(b,"10023",0)<Json.GetNumber(b,"10024",0));
        foreach(int id in RuneIds){
            int turn;
            if(turns==null || !turns.TryGetValue(id,out turn) || turn==0 || !Owned(me,id))continue;
            if(turn<1 || turn>8)throw new Exception("刻纹动数须为 1 至 8");
            targets[id]=turn;timed=true;
        }
        if(Owned(me,13020))targets[13020]=0;
    }
    // Only infer a first-use slot on the first forward pass. Stop at an unidentifiable play.
    static int[] Positions(Hit hit,Items cards){
        var pos=new int[cards.Count];
        if(hit.originalSlots.Count>0 && hit.originalSlots[0]>=0){
            for(int i=0;i<hit.originalSlots.Count;i++){
                int slot=hit.originalSlots[i]-1;
                if(slot>=0 && slot<pos.Length && pos[slot]==0)pos[slot]=i+1;
            }
            return pos;
        }
        int next=0;
        for(int j=0;j<hit.played.Count && next<cards.Count;j++){
            int id=hit.played[j];
            if(id<=0)break;
            int k=next;
            while(k<cards.Count && Convert.ToInt32(cards[k])!=id)k++;
            if(k==cards.Count)break;
            if(k!=next){
                for(int z=0;z<cards.Count;z++)
                    if(z!=k && Convert.ToInt32(cards[z])==id)return pos;
            }
            pos[k]=j+1;next=k+1;
        }
        return pos;
    }
    static int Portion(Hit hit,int index){
        int sum=0;
        for(int j=index;j<hit.played.Count && hit.playedAt[j]==hit.playedAt[index];j++)
            sum+=Math.Max(0,hit.dealt[j]);
        return sum;
    }
    bool Locate(Plan p,Obj locked){
        if(targets.Count==0)return true;
        Hit x=BattleMode.Last(mode)?p.last:p.first,y=BattleMode.First(mode)?p.first:p.last;
        var a=Positions(x,p.cards);var b=Positions(y,p.cards);
        var grid=new Scenario{slots=p.cards.Count};
        foreach(var kv in targets){
            int id=kv.Key,turn=kv.Value,slot=-1,score=-1;
            string key=N(id);
            if(locked!=null && turn>0 && (!x.runeTurns.Contains(id*100+turn) || !y.runeTurns.Contains(id*100+turn)))return false;
            for(int i=grid.Low(id)-1;i<grid.High(id);i++){
                if(locked!=null && (!locked.ContainsKey(key) || Convert.ToInt32(locked[key])!=i))continue;
                int l=a[i]-1,r=b[i]-1;
                if(l<0 || r<0)continue;
                if(turn!=0 && (x.playedAt[l]!=turn || y.playedAt[r]!=turn))continue;
                // Prefer the last legal slot in a requested turn. Absorption still uses damage.
                int value=turn!=0?i:Math.Min(Portion(x,l),Portion(y,r));
                if(value>score){slot=i;score=value;}
            }
            if(slot<0){
                if(turn!=0)return false;
                if(locked!=null && locked.ContainsKey(key))p.slots[key]=locked[key];
                continue;
            }
            p.slots[key]=slot;
        }
        return true;
    }
    public string Advice(Plan p){
        string s="";
        foreach(var kv in p.slots)s+="  "+EffectNames.Get(int.Parse(kv.Key)).Replace("刻纹","")+"第"+N(Convert.ToInt32(kv.Value)+1)+"格";
        return s;
    }

    public int Batches(){return train?3:historical?1:2;}
    public int mode;
    public Race(string input):this(input,0){}
    public Race(string input,int selected):this(input,selected,null){}
    readonly int[] fixedSlots=new int[8];
    public int FixedAt(int index){return fixedSlots[index];}
    public Items UnpinnedPool(){
        var free=new Items(pool);
        foreach(int id in fixedSlots)if(id>0 && !Take(free,id))throw new Exception("固定牌不在当前牌池");
        return free;
    }
    public int TrainingRankAt(int i){
        int rank;
        return trainingRanks.TryGetValue(i,out rank)?rank:int.MaxValue;
    }
    readonly List<int> required=new List<int>();
    bool constrained;
    readonly int[] moveCards=new int[8],moveNumbers=new int[8];
    int moveCount;
    public bool timed;
    public readonly bool historical;
    public Race(string input,int selected,int[] rules):this(input,selected,rules,null){}
    public Race(string input,int selected,int[] rules,int[] moves){
        mode=selected;
        request=Json.ParseObject(input);
        me=Json.GetObject(request,"me");
        board=Json.GetArray(me,"cards");
        hand=Json.GetArray(me,"handCards")??new Items();
        for(int i=0;i<board.Count;i++)if(Convert.ToInt32(board[i])>0)pool.Add(board[i]);
        for(int i=0;i<hand.Count;i++)if(Convert.ToInt32(hand[i])>0)pool.Add(hand[i]);
        var xs=Json.GetArray(me,"xianMoStrategies");
        if(xs!=null)for(int i=0;i<xs.Count;i++)if(Convert.ToInt32(xs[i])==2015)limit=3;
        var foe=Json.GetObject(request,"foe");
        var deck=Json.GetArray(foe,"cards");
        historical=Json.GetBool(request,"historicalDeck",false);
        if(historical)request.Remove("historicalDeck");
        else if(BattleMode.Dream(mode)){
            while(deck.Count<8)deck.Add(1000018);
            deck[7]=348;
        }else if(BattleMode.Defense(mode))deck[0]=5020015;
        if(moves!=null){
            if(rules==null || moves.Length!=rules.Length || moves.Length!=board.Count+hand.Count)throw new Exception("牌池已变化，请重新选牌");
            int[] merged=new int[rules.Length];
            int directCount=0;
            for(int i=0;i<moves.Length;i++){
                merged[i]=rules[i];
                int move=moves[i];
                if(move==0)continue;
                if(move<1 || move>8)throw new Exception("指定动数须在1至8之间");
                directCount++;
                if(directCount>8)throw new Exception("指定动数最多8项");
                int id=Convert.ToInt32(i<board.Count?board[i]:hand[i-board.Count]);
                if(id<=0)throw new Exception("空位不能指定动数");
                moveCards[moveCount]=id;moveNumbers[moveCount++]=move;timed=true;
                if(merged[i]==0)merged[i]=-1;
            }
            rules=merged;
        }
        ConfigureRules(rules);
        var initial=Arrange(board);
        candidates.Add(initial);
    }
    public bool Ready(){
        return !BattleMode.Song(mode) || HasSong(board);
    }
    static bool HasSong(Items row){foreach(object x in row)if(IsSong(Convert.ToInt32(x)))return true;return false;}
    public static bool IsSong(int id){return id==5000015 || id==5010015 || id==5020015;}
    // ct 1 and 3 in the bundled battle_config.json.
    static readonly int[] restricted={17,23,26,28,38,41,42,49,50,51,52,65,66,67,69,70,74,79,81,89,95,128,131,133,134,135,139,140,156,157,158,160,162,175,178,185,187,190,192,194,199,201,206,207,208,214,266,269,277,306,317,324,330,344,345,356,370,387,388,392,400,403,416,418,422,426,428,429,430,431,432,433,434,439,448,455,457,458,475,10017,10023,10026,10028,10038,10041,10042,10049,10050,10051,10052,10065,10066,10067,10069,10070,10074,10079,10081,10089,10095,10128,10131,10133,10134,10135,10139,10140,10156,10157,10158,10160,10162,10185,10187,10190,10192,10194,10199,10201,10206,10207,10208,10214,10266,10269,10277,10306,10317,10324,10330,10344,10345,10356,10388,10392,10400,10403,10416,10418,10422,10426,10428,10429,10430,10431,10432,10433,10434,10439,10448,10455,10457,10458,10475,20017,20023,20026,20028,20038,20041,20042,20049,20050,20051,20052,20065,20066,20067,20069,20070,20074,20079,20081,20089,20095,20128,20131,20133,20134,20135,20139,20140,20156,20157,20158,20160,20162,20185,20187,20190,20192,20194,20199,20201,20206,20207,20208,20214,20266,20269,20277,20306,20317,20324,20330,20356,20388,20392,20400,20403,20416,20418,20422,20426,20428,20429,20430,20431,20432,20433,20434,20439,20448,20455,20457,20458,20475,1000026,1000034,1000051,1000053,1000057,1000065,1000066,1000077,1000083,1000084,1000088,1000096,1000118,1010026,1010034,1010051,1010053,1010057,1010065,1010066,1010077,1010083,1010084,1010088,1010096,1010118,1020026,1020034,1020051,1020053,1020057,1020065,1020066,1020077,1020083,1020084,1020088,1020096,1020118,1030077,1030083,1030084,1030087,1040077,1040083,1040084,1040087,2000001,2000002,2000003,2000004,2000005,2000007,2000008,2000010,2000011,2000013,2010001,2010002,2010003,2010004,2010005,2010007,2010008,2010010,2010011,2010013,2020001,2020002,2020003,2020004,2020005,2020007,2020008,2020010,2020011,2020013,3000001,3000002,3000003,3000004,3000005,3000007,3000008,3000011,3000012,3000013,3000014,3010001,3010002,3010003,3010004,3010005,3010007,3010008,3010011,3010012,3010013,3010014,3020001,3020002,3020003,3020004,3020005,3020007,3020008,3020011,3020012,3020013,3020014,4000014,4000027,4000037,4000045,4000048,4000049,4000057,4000064,4000066,4000072,4000084,4000086,4000088,4000092,4000098,4000100,4000119,4010014,4010027,4010037,4010045,4010048,4010049,4010057,4010064,4010066,4010072,4010084,4010086,4010088,4010092,4010098,4010100,4010119,4020014,4020027,4020037,4020045,4020048,4020049,4020057,4020064,4020066,4020072,4020084,4020086,4020088,4020092,4020098,4020100,4020119,4030072,4030084,4030086,4030088,4040072,4040084,4040086,4040088,5000003,5000005,5000006,5000007,5000008,5000010,5000013,5000015,5010003,5010005,5010006,5010007,5010008,5010010,5010013,5010015,5020003,5020005,5020006,5020007,5020008,5020010,5020013,5020015,6000013,6010013,6020013,7000016,7000023,7000029,7000031,7000036,7000058,7000065,7000073,7000081,7000087,7000094,7000104,7000106,7000108,7010016,7010023,7010029,7010031,7010036,7010058,7010065,7010073,7010081,7010087,7010094,7010104,7010106,7010108,7020016,7020023,7020029,7020031,7020036,7020058,7020065,7020073,7020081,7020087,7020094,7020104,7020106,7020108,7030074,7030081,7030087,7030090,7040074,7040081,7040087,7040090,8000001,8000002,8000004,8000005,8000007,8000008,8000010,8000011,8000013,8000016,8010001,8010002,8010004,8010005,8010007,8010008,8010010,8010011,8010013,8010016,8020001,8020002,8020004,8020005,8020007,8020008,8020010,8020011,8020013,8020016,9020009,9020011,9020018,9020019,9020027,10000026,10000044,10000050,10000053,10000055,10000065,10000066,10000069,10000073,10000076,10000085,10000088,10000090,10000098,10010026,10010044,10010050,10010053,10010055,10010065,10010066,10010069,10010073,10010076,10010085,10010088,10010090,10010098,10020026,10020044,10020050,10020053,10020055,10020065,10020066,10020069,10020073,10020076,10020085,10020088,10020090,10020098,10030069,10030073,10030076,10030085,10030088,10040069,10040073,10040076,10040085,10040088,11000003,11000004,11000007,11000008,11000011,11000012,11000021,11010003,11010004,11010007,11010008,11010011,11010012,11010021,11020003,11020004,11020007,11020008,11020011,11020012,11020021,99000113,99000200,99000201,99000202,99000203,99000204,99000205,99000206,99000207,99000208,99000209,99000210,99000211,99000212,99010113,99010200,99010201,99010202,99010203,99010204,99010205,99010206,99010207,99010208,99010209,99010210,99010211,99010212,99020113,99020200,99020201,99020202,99020203,99020204,99020205,99020206,99020207,99020208,99020209,99020210,99020211,99020212};
    static Dictionary<int,bool> liveTypes;
    public static void SetCardTypes(Obj cards){
        var types=new Dictionary<int,bool>();
        foreach(var item in cards){
            int id;
            if(!int.TryParse(item.Key,out id))continue;
            var row=item.Value as Obj;
            if(row==null || !row.ContainsKey("ct"))continue;
            int ct=(int)Json.GetNumber(row,"ct",0);
            types[id]=ct==1 || ct==3;
        }
        liveTypes=types;
    }
    internal static bool Limited(int id){
        bool limited;
        if(liveTypes!=null && liveTypes.TryGetValue(id,out limited))return limited;
        int lo=0,hi=restricted.Length-1;
        while(lo<=hi){
            int mid=(lo+hi)/2;
            if(restricted[mid]==id)return true;
            if(restricted[mid]<id)lo=mid+1;else hi=mid-1;
        }
        return false;
    }
    // One entry per original board slot, then per hand card. -1 means required anywhere.
    void ConfigureRules(int[] rules){
        int pinned=0;
        if(rules!=null){
            if(rules.Length!=board.Count+hand.Count)throw new Exception("牌池已变化，请重新选牌");
            int wanted=0;
            for(int i=0;i<rules.Length;i++){
                int pos=rules[i];
                if(pos==0)continue;
                int id=Convert.ToInt32(i<board.Count?board[i]:hand[i-board.Count]);
                if(id<=0)throw new Exception("空位不能设为必带或固定");
                if(pos==-1 || pos>100){
                    if(++wanted>3)throw new Exception("必带牌最多3张");
                    // 101..108 encode a fixed card also marked as mandatory.
                    if(!required.Contains(id))required.Add(id);
                    if(pos==-1)continue;
                    pos-=100;
                }
                if(pos<1 || pos>board.Count)throw new Exception("目标格尚未开放");
                if(fixedSlots[pos-1]!=0)throw new Exception("第"+N(pos)+"格已被占用");
                fixedSlots[pos-1]=id;pinned++;
            }
        }
        if(BattleMode.Song(mode)){
            if(!HasSong(pool))throw new Exception("困仙模式需要天音困仙曲");
            timed=true;
        }
        constrained=pinned+required.Count>0;
        var missingRequired=new List<int>();
        foreach(int id in required)if(Array.IndexOf(fixedSlots,id)<0)missingRequired.Add(id);
        if(pinned+missingRequired.Count>board.Count)throw new Exception("必带和固定牌超过开放格数");
        int used=0;
        for(int i=0;i<board.Count;i++)if(Limited(fixedSlots[i]))used++;
        foreach(int id in missingRequired)if(Limited(id))used++;
        if(used>limit)throw new Exception("消耗与持续牌合计最多"+N(limit)+"张，请调整必带或固定牌");
    }
    static bool Take(Items src,int id){
        if(id<=0)return false;
        for(int i=0;i<src.Count;i++)if(Convert.ToInt32(src[i])==id){src.RemoveAt(i);return true;}
        return false;
    }
    Items Arrange(Items source){
        if(!constrained)return source;
        bool fits=true;
        var available=new Items(source);
        for(int i=0;i<board.Count;i++)if(fixedSlots[i]!=0){
            if(Convert.ToInt32(source[i])!=fixedSlots[i])fits=false;
            if(!Take(available,fixedSlots[i]))fits=false;
        }
        for(int i=0;i<required.Count;i++){
            // 固定位上的同名牌已经满足存在性，不重复占用副本。
            if(Array.IndexOf(fixedSlots,required[i])>=0)continue;
            if(!Take(available,required[i]))fits=false;
        }
        if(fits)return source;
        var free=new Items(source);
        var result=new Items();
        int spaces=board.Count,quota=limit;
        for(int i=0;i<board.Count;i++){
            int id=fixedSlots[i];result.Add(id);
            if(id==0)continue;
            Take(free,id);spaces--;
            if(Limited(id))quota--;
        }
        var need=new List<int>();
        foreach(int id in required)if(Array.IndexOf(fixedSlots,id)<0)need.Add(id);
        spaces-=need.Count;
        for(int i=0;i<need.Count;i++)if(Limited(need[i]))quota--;
        var order=new List<int>();
        for(int i=0;i<free.Count;i++){
            int id=Convert.ToInt32(free[i]);
            if(need.Remove(id)){order.Add(id);continue;}
            if(spaces==0 || (Limited(id) && quota==0))continue;
            order.Add(id);spaces--;
            if(Limited(id))quota--;
        }
        for(int i=0;i<need.Count;i++)order.Add(need[i]);
        int j=0;
        for(int i=0;i<result.Count && j<order.Count;i++)if(fixedSlots[i]==0)result[i]=order[j++];
        return result;
    }
    Obj ScenarioRequest(int test){
        var data=new Obj(request);
        if(test>0 && !historical){
            var foe=new Obj(Json.GetObject(request,"foe"));
            var deck=new Items(Json.GetArray(foe,"cards"));
            for(int i=0;i<deck.Count;i++)if(Convert.ToInt32(deck[i])==1000018)deck[i]=2020011;
            foe["cards"]=deck;
            data["foe"]=foe;
        }
        data["useClientTemporaryCardTiming"]=true;
        return data;
    }
    public string Solve(){
        var data=ScenarioRequest(batch==2?0:batch);
        data["me"]=new Obj(me){{"initial",candidates[0]}};
        ((Obj)data["me"])["cards"]=pool;
        ((Obj)data["me"])["handCards"]=new Items();
        data["slots"]=board.Count;data["searchMode"]="rank";data["timeLimitMs"]=320;
        data["first"]=BattleMode.NativeOrder(mode);
        data["threads"]=4;data["earlyKill"]=true;data["topN"]=timed?60:30;
        data["maxConsumeSustain"]=limit;data["scoreTiPo"]=train && batch==2;
        data["allowRefine"]=true;
        // Native constraint request (YxBattleSim 1.0.x). Older shipped natives
        // ignore these fields; the post-solve checks below remain the fallback.
        var requiredCards=new Items();
        foreach(int id in required)requiredCards.Add(new Obj{{"cardId",id}});
        var fixedPositions=new Obj();
        for(int i=0;i<board.Count;i++)if(fixedSlots[i]!=0)fixedPositions[N(i)]=fixedSlots[i];
        var requiredActions=new Items();
        for(int i=0;i<moveCount;i++)requiredActions.Add(new Obj{{"n",moveNumbers[i]},{"cardId",moveCards[i]}});
        data["requiredCards"]=requiredCards;
        data["fixedSlots"]=fixedPositions;
        data["requiredActions"]=requiredActions;
        return Json.Serialize(data);
    }
    static string CandidateKey(Items cards){return string.Join(",",cards);}
    Items HandFor(Items cards){
        if(ReferenceEquals(cards,board) && !constrained)return hand;
        Items stored;
        if(candidateHands.TryGetValue(CandidateKey(cards),out stored))return new Items(stored);
        return Remaining(cards);
    }
    Items Remaining(Items cards){
        Items left=new Items(pool);
        for(int i=0;i<cards.Count;i++){
            int id=Convert.ToInt32(cards[i]);
            if(id==0)continue;
            int j=0;
            while(j<left.Count && Convert.ToInt32(left[j])!=id)j++;
            if(j==left.Count)return null;
            left.RemoveAt(j);
        }
        return left;
    }
    // scoreTiPo returns an ordered candidate list, not a physique delta.
    // An unchanged list gives no preference signal over the baseline solve.
    Items ordinaryBoards;
    static Items OrderedBoards(Items rows){
        var list=new Items();
        if(rows!=null)foreach(Obj row in rows)list.Add(Json.GetArray(row,"cards"));
        return list;
    }
    public void Accept(Obj result){
        var rows=Json.GetArray(result,"best");
        if(train && batch==0)ordinaryBoards=OrderedBoards(rows);
        bool prefer=train && batch==2 && ordinaryBoards!=null && ordinaryBoards.Count>0 &&
            Json.Serialize(ordinaryBoards)!=Json.Serialize(OrderedBoards(rows));
        if(rows!=null)for(int i=0;i<rows.Count;i++){
            Obj item=(Obj)rows[i];
            var cards=Json.GetArray(item,"cards");
            if(cards==null || cards.Count!=board.Count)continue;
            bool plain=Remaining(cards)!=null;
            var handAfter=Json.GetArray(item,"remainingHand");
            // A synthesized board has upgraded ids that are not in the
            // pre-synthesis pool.  Its remainingHand is authoritative.
            if(!plain && (handAfter==null || constrained))continue;
            var original=cards;
            cards=Arrange(cards);
            if(cards==null)continue;
            if(plain && Remaining(cards)==null)continue;
            if(!plain && Remaining(cards)!=null)plain=true;
            int index=AddCandidate(cards,plain?null:handAfter);
            if(BattleMode.Song(mode) && i<10)SeedOpeners(cards);
            if(prefer && original==cards && !trainingRanks.ContainsKey(index))trainingRanks[index]=i;
        }
        batch++;
    }
    // Never patch the displayed deck. Additional layouts enter the regular two-pass verifier.
    public void FillVariants(int max){
        int count=candidates.Count;
        for(int i=0;i<count&&candidates.Count<count+max;i++){
  var src=candidates[i];bool hasEmpty=false;
  for(int z=0;z<src.Count;z++)if(Convert.ToInt32(src[z])==0){hasEmpty=true;break;}
  if(!hasEmpty)continue;
            var left=Remaining(src);if(left==null||left.Count==0)continue;
            int slots=limit;foreach(var x in src)if(Limited(Convert.ToInt32(x)))slots--;
            for(int k=0;k<Math.Min(3,left.Count)&&candidates.Count<count+max;k++){
                int quota=slots;var row=new Items(src);int cursor=0;
                for(int j=0;j<row.Count;j++){
                    if(Convert.ToInt32(row[j])!=0||fixedSlots[j]!=0)continue;
                    while(cursor<left.Count){
                        int id=Convert.ToInt32(left[(k+cursor++)%left.Count]);
                        if(id<=0||Limited(id)&&quota<=0)continue;
                        if(Limited(id))quota--;
                        row[j]=id;break;
                    }
                }
                AddCandidate(row);
            }
        }
    }
    public void CopyBatch(Race source,int start,int count){
        candidates.Clear();
        for(int i=start;i<start+count;i++){
            var row=source.candidates[i];
            source.candidateHands.TryGetValue(CandidateKey(row),out var handAfter);
            AddCandidate(row,handAfter);
        }
    }
    public bool Reuse(Items cards){
        if(cards==null || cards.Count!=board.Count || Remaining(cards)==null)return false;
        cards=Arrange(cards);
        if(cards==null)return false;
        int count=0;
        foreach(var card in cards)if(Limited(Convert.ToInt32(card)))count++;
        if(count>limit || Remaining(cards)==null)return false;
        AddCandidate(cards);
        return true;
    }
    int AddCandidate(Items cards,Items handAfter=null){
        for(int j=0;j<candidates.Count;j++){
            bool equal=true;
            for(int k=0;k<cards.Count;k++)if(Convert.ToInt32(cards[k])!=Convert.ToInt32(candidates[j][k])){equal=false;break;}
            if(equal)return j;
        }
        candidates.Add(cards);
        if(handAfter!=null)candidateHands[CandidateKey(cards)]=new Items(handAfter);
        return candidates.Count-1;
    }
    // Seed direct and chained openers. Only the simulated action log decides legality.
    public void SeedOpeners(Items source){
        if(!BattleMode.Song(mode))return;
        var seen=new HashSet<int>();
        foreach(object item in pool){
            int id=Convert.ToInt32(item);
            if(!IsSong(id) || !seen.Add(id))continue;
            for(int j=0;j<source.Count;j++){
                if(fixedSlots[j]!=0)continue;
                var row=new Items(source);
                int at=-1;for(int k=0;k<row.Count;k++)if(Convert.ToInt32(row[k])==id){at=k;break;}
                if(at>=0 && fixedSlots[at]==0)row[at]=row[j];
                row[j]=id;
                if(Reuse(row) || at>=0)continue;
                // If a third sustained card would exceed the cap, let an unpinned
                // sustained card give way instead of discarding the opener.
                for(int i=0;i<source.Count;i++){
                    if(i==j || fixedSlots[i]!=0 || !Limited(Convert.ToInt32(source[i])))continue;
                    var alternate=new Items(row);alternate[i]=source[j];Reuse(alternate);
                }
            }
        }
    }
    public bool RequiredPlayed(Hit h,int horizon=10){
        foreach(int id in required){
            int i=h.played.IndexOf(id);
            if(i<0 || h.playedAt[i]>horizon)return false;
        }
        return true;
    }
    public bool RequiredPlayed(Plan p,int horizon=10){
        return (BattleMode.Last(mode)||RequiredPlayed(p.first,horizon))&&(BattleMode.First(mode)||RequiredPlayed(p.last,horizon));
    }
    bool Matches(Hit h){
        if(!RequiredPlayed(h))return false;
        if(BattleMode.Song(mode) && h.CountAt(1,5000015)+h.CountAt(1,5010015)+h.CountAt(1,5020015)==0)return false;
        for(int i=0;i<moveCount;i++)
            if(h.CountAt(moveNumbers[i],moveCards[i])==0)return false;
        return true;
    }
    bool MatchesPlan(Plan p){
        return (BattleMode.Last(mode) || Matches(p.first)) && (BattleMode.First(mode) || Matches(p.last));
    }
    // Rebuild the exact same predict request a verified plan was checked with,
    // optionally overriding the opponent's rune grid.  Used only for the
    // worst-case rune-position re-check; the deck itself is never re-searched.
    public bool CheckRules(Plan result,Plan original){
        return MatchesPlan(result) && Locate(result,original.slots);
    }
    public string PredictCheck(Plan plan,bool pills,Obj foeTemp){
        var data=ScenarioRequest(pills?1:0);
        var side=new Obj(me);
        side["cards"]=plan.cards;
        side["handCards"]=plan.handAfter ?? HandFor(plan.cards);
        var placement=plan.slots;
        if(placement!=null && placement.Count>0){
            var temp=new Obj(Json.GetObject(side,"xianMoTempDatas")??new Obj());
            foreach(var item in placement)temp[item.Key]=item.Value;
            side["xianMoTempDatas"]=temp;
        }
        data["me"]=side;
        if(foeTemp!=null){
            var foe=new Obj(Json.GetObject(data,"foe"));
            foe["xianMoTempDatas"]=foeTemp;
            data["foe"]=foe;
        }
        return Json.Serialize(data);
    }
    public string Predict(){
        var data=ScenarioRequest(stage);
        var side=new Obj(me);
        side["cards"]=candidates[at];
        side["handCards"]=HandFor(candidates[at]);
        var placement=stage==0?pendingSlots:baseline[at].slots;
        if(placement!=null && placement.Count>0){
            var temp=new Obj(Json.GetObject(side,"xianMoTempDatas")??new Obj());
            foreach(var item in placement)temp[item.Key]=item.Value;
            side["xianMoTempDatas"]=temp;
        }
        data["me"]=side;
        return Json.Serialize(data);
    }
    void Rank(Plan p){
        for(int i=0;i<3;i++){
            int h=(fastest<=10?fastest:10)+i;
            if(h>10)break;
            if(p.BetterAt(best[i],h))best[i]=p;
        }
    }
    public void Record(Obj result){
        RecordPlan(Plan.Read(result,candidates[at]));
    }
    internal void RecordPlan(Plan a){
        a.mode=mode;checks++;
        a.handAfter=HandFor(candidates[at]);
        a.synthesized=Remaining(candidates[at])==null;
        var locked=stage==0?pendingSlots:baseline[at].slots;
        bool fits=Locate(a,locked);
        if(stage==0 && locked==null && fits && a.slots.Count>0){
            pendingSlots=a.slots;return;
        }
        pendingSlots=null;
        a.valid=fits && MatchesPlan(a);
        if(trainingRanks.ContainsKey(at))a.trainingRank=trainingRanks[at];
        if(stage==0){
            baseline.Add(a);
            if(a.Both(10))fastest=Math.Min(fastest,a.Deadline());
            at++;
            if(historical){
                // Actual opponents stop at lethal. Reuse that trace, never swap real cards for pills.
                if(a.Both(10)){
                    a.pills=new Plan{first=a.first,last=a.last,cards=a.cards,mode=mode};
                    Rank(a);
                }
                return;
            }
            if(at<candidates.Count)return;
            // 沙包：即使首轮无人斩杀，也继续用 DLL 的「大还丹」回复目标测到 10 动的累计伤害。
            stage=1;at=0;
            if(timed)fastest=11;
        }else{
            Plan p=baseline[at];
            p.pills=a;
            if(a.valid){
                if(timed && p.Both(10) && p.Deadline()<fastest){
                    fastest=p.Deadline();
                    for(int i=0;i<3;i++)best[i]=null;
                    for(int j=0;j<at;j++)if(baseline[j].pills!=null && baseline[j].pills.valid)Rank(baseline[j]);
                }
                Rank(p);
            }
            at++;stage=1;
        }
    }
 }
}
