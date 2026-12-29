using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using Yx.ModSdk;
using Yx.ModSdk.Unity;
using Yx.ModSdk.Game;
using Yx.Shared;
using Items=System.Collections.Generic.List<object>;
using Obj=System.Collections.Generic.Dictionary<string,object>;
using static DamageProbe.Prediction;

namespace DamageProbe {
 // Read-only snapshot extraction for the formal WebView2 overlay.
 // The same shared Race/Scenario core is used by the old Unity validation
 // build; this file only describes what the host may see.
 public sealed partial class Probe {
    readonly Scenario sim=new Scenario();
    static readonly string[] herbNames={"归元草","金梭兰","愈甘菊","神力草","飞枭灵芝","穿肠紫蕨","归岩草","火梭兰","失力草","清甘菊","影枭灵芝"};
    static readonly int[] herbKeys={10008,10009,10010,10011,10012,10013,10014,10017,10018,10019,10020};
    static readonly string[] heroes={
        "牧逸风","炎雪","龙瑶","林小月","陆剑心","黎承云",
        "谭舒雁","炎尘","曜灵","姜袭明","吴策","风绪",
        "吾行之","杜伶鸳","花沁蕊","慕虎","南宫生","祁忘忧",
        "小布","屠馗","叶冥冥","姬方生","李㵘","聆羽"};

    static List<object> Numbers(List<int> data){
        var a=new List<object>();
        if(data!=null)for(int i=0;i<data.Count;i++)a.Add(data[i]);
        return a;
    }
    static Obj Map(Dictionary<int,int> data){
        var o=new Obj();
        if(data!=null)foreach(var pair in data)o[N(pair.Key)]=pair.Value;
        return o;
    }
    static Obj Talents(Dictionary<int,Proto.BattleTalentData> data){
        var o=new Obj();
        if(data!=null)foreach(var pair in data)if(pair.Value!=null)o[N(pair.Key)]=Numbers(pair.Value.commonParams);
        return o;
    }
    static List<object> Choices(List<Proto.SelectionData> data){
        var a=new List<object>();
        // SelectionData.id is the selection group; the chosen strategy is in
        // .selected (HasXianMoStrategy/HasFateStrategy compare the same field).
        // Using .id dropped manually selected 百家仙命 such as 断肠之音 (1004).
        if(data!=null)for(int i=0;i<data.Count;i++)if(data[i]!=null && data[i].selected>0)a.Add(data[i].selected);
        return a;
    }
    static string Hero(int id){
        int sect=id/1000000,index=id%1000000;
        if(sect>=1 && sect<=4 && index>=1 && index<=6)return heroes[(sect-1)*6+index-1];
        return id>0?"角色 #"+N(id):"角色未知";
    }
    readonly RuneHistory history=new RuneHistory();
    string searchSession;
    void UpdateHistory(string self,int characterId,int round,FoeRead foe){
        try{
            var m=BattleManager.Instance;
            if(m==null || m.currentGameStatus==null || m.currentGameStatus.round!=round)return;
            searchSession=m.currentGameStatus.codeId.ToString(CultureInfo.InvariantCulture)+"/"+
                m.currentGameStatus.beginTs.ToString(CultureInfo.InvariantCulture)+"/"+self;
            history.Begin(m.currentGameStatus.codeId,m.currentGameStatus.beginTs,characterId,self,round,dataDir);
            if(self==history.OwnerUid && foe.Matched && foe.Player!=null)history.RememberOpponent(round,foe.Player.uid);
            var players=m.currentGameStatus.battlePlayerDatas;
            if(players!=null){
                // Normally lastRoundData is the round before the current
                // placement round. After the final battle the game can stay
                // on the same round number, while lastRoundData already
                // contains that completed round. Use the finished result's
                // own round number instead of assuming round-1.
                int finished=0;
                var oldResults=m.previousAllBattleResults;
                if(oldResults!=null && oldResults.battleResults!=null)
                    foreach(var result in oldResults.battleResults)if(result!=null)finished=Math.Max(finished,result.round);
                var nowResults=m.currentAllBattleResults;
                if(nowResults!=null && nowResults.battleResults!=null)
                    foreach(var result in nowResults.battleResults)if(result!=null)finished=Math.Max(finished,result.round);
                var latestResult=BattleManager.currentBattleResult;
                if(latestResult!=null)finished=Math.Max(finished,latestResult.round);
                int when=finished>0?Math.Min(round,finished):round-1;
                if(when>=1)for(int i=0;i<players.Count;i++)history.RememberDeck(players[i],when);
            }
            history.Capture(m.previousAllBattleResults);
            history.Capture(m.currentAllBattleResults);
            history.Capture(BattleManager.currentBattleResult);
            history.Flush();
        }catch(Exception){ /* history is optional on clients which omit past results */ }
    }
    sealed class FoeRead {
        public Proto.BattlePlayerData Player;
        public bool Matched,Known;
        public string Status="unknown",Caption="本轮对手  待公布";
        public List<int> Strategies;
    }
    // Keep unknown / loading / no-opponent / known-empty distinct.  Only a
    // player who is actually the next opponent of this round is accepted.
    FoeRead ReadFoe(Proto.BattlePlayerData me,int round){
        var info=new FoeRead();
        try{
            var manager=BattleManager.Instance;
            if(manager==null)return info;
            var status=manager.currentGameStatus;
            if(status==null || status.round!=round || status.battlePlayerDatas==null){
                info.Status="loading";info.Caption="本轮对手  读取中";return info;
            }
            var players=status.battlePlayerDatas;
            string target=me.nextOpponent;
            bool foundSelf=false;
            for(int i=0;i<players.Count;i++){
                var player=players[i];
                if(player==null || player.uid!=me.uid || player.isMirror)continue;
                foundSelf=true;
                if(!String.IsNullOrEmpty(target) && !String.IsNullOrEmpty(player.nextOpponent)
                    && target!=player.nextOpponent){
                    info.Status="loading";info.Caption="本轮对手  同步中";return info;
                }
                target=player.nextOpponent;
                break;
            }
            if(!foundSelf){info.Status="loading";info.Caption="本轮对手  同步中";return info;}
            if(String.IsNullOrEmpty(target) || target==me.uid){
                info.Status="none";info.Caption="本轮对手  待公布";return info;
            }
            for(int i=0;i<players.Count;i++){
                var foe=players[i];
                if(foe==null || foe.uid!=target)continue;
                info.Player=foe;info.Matched=true;info.Status="matched";
                string name=String.IsNullOrEmpty(foe.username)?"未命名":foe.username;
                name=name.Replace("<","＜").Replace(">","＞").Replace("\n"," ").Replace("\r"," ");
                info.Caption="本轮对手  "+name+" · "+Hero(foe.characterId)+(foe.isMirror?"（镜像）":"");
                var prev=foe.lastRoundData;
                if(prev!=null && prev.xianMoStrategies!=null){
                    info.Known=true;info.Strategies=prev.xianMoStrategies;
                }
                return info;
            }
            info.Status="loading";info.Caption="本轮对手  读取中";
            return info;
        }catch(Exception){
            info.Status="unknown";info.Caption="本轮对手  暂不可用";info.Player=null;info.Matched=false;
            info.Known=false;info.Strategies=null;
            return info;
        }
    }
    static bool IsGrid(int id){return EffectNames.Get(id).EndsWith("刻纹");}
    // Only these battle xianmo have the game's "主动使用：禁用此效果，再次使用解除禁用"
    // text.  Runes (name ends 刻纹) instead re-select a slot and cannot be turned off;
    // the other passives cannot be disabled either.
    static readonly HashSet<int> ToggleableXianMo=new HashSet<int>{
        1001,1002,1003,1004,1005,1006,1007,1008,1009,1010,
        3001,5010,7036,7094,7116,7135,7147,23069,30014,31014,7155,33002,33007
    };
    // Two 仙命 switch between 效果1/效果2 rather than disabling.  tempDatas=0 is
    // 效果1 (the game's default), tempDatas=1 is 效果2: 30003 龙瑶-唤雨 and 30023 李㵘-志坚.
    static readonly HashSet<int> ModeSwitchXianMo=new HashSet<int>{30003,30023};
    // All switchable battle 仙命 are kept available to the opponent so their
    // current on/off choice stays visible.  The two mode-switch 仙命 below are
    // always kept when owned and forced to the harmful mode.
    static readonly HashSet<int> FoeSwitchableXianMo=new HashSet<int>{
        1001,1002,1003,1004,1005,1006,1007,1008,1009,1010,
        3001,5010,7036,7094,7116,7135,7147,23069,30014,31014,7155,33002,33007
    };
    // 1005 困仙之音 is special: the drawer's two-person slider enables it per
    // owner (0..owners.length), so it must stay in the foe effects list.  Its
    // values default to 0 and are controlled only by that slider.
    static bool FoeStrategyRelevant(int id){
        if(ModeSwitchXianMo.Contains(id))return true;
        return !ToggleableXianMo.Contains(id) || FoeSwitchableXianMo.Contains(id);
    }
    Obj EffectSide(List<int> owned,bool foeSide=false){
        var items=new Items();
        if(owned!=null){
            var seen=new HashSet<int>();
            for(int i=0;i<owned.Count;i++){
                int id=owned[i];
                if(!seen.Add(id))continue;
                string name=EffectNames.Get(id);
                if(name=="")continue;
                var item=new Obj{{"id",id},{"name",name},{"toggle",ToggleableXianMo.Contains(id)},{"modeSwitch",!foeSide&&ModeSwitchXianMo.Contains(id)}};
                if(foeSide && id==30023){item["forcedValue"]=1;item["modeText"]="效果1（默认）";} // 减受伤攻
                if(foeSide && id==30003){item["forcedValue"]=0;item["modeText"]="效果2（默认）";} // 恢复
                items.Add(item);
            }
        }
        return new Obj{{"known",owned!=null},{"items",items}};
    }
    static Obj Pending(string status,string message){
        return new Obj{{"status",status},{"message",message},{"version","1.0.3"}};
    }
    Obj BuildPacket(){
        // The last battle has no following placement tick to pick up its
        // lastRoundData. Capture finished results from every scene so that the
        // final round of a game is not left one round behind.
        try{
            var bm=BattleManager.Instance;
            if(bm!=null){
                history.Capture(bm.previousAllBattleResults);
                history.Capture(bm.currentAllBattleResults);
                history.Capture(BattleManager.currentBattleResult);
                history.Flush();
            }
        }catch{}
        diagStage="detect";
        GameScene scene=SceneDetector.Detect();
        diagStage="scene="+((int)scene).ToString(CultureInfo.InvariantCulture);
        if(scene==GameScene.Lobby)return Pending("lobby","进入修炼阶段后显示实时数据");
        if(scene!=GameScene.Placement || SceneDetector.IsObserver())
            return Pending("waiting","等待进入本人修炼阶段");
        diagStage="state";
        var state=StateApi.Self();var roundInfo=StateApi.Round();
        if(!state.Ok || !roundInfo.Ok)return Pending("loading","等待读取备战数据");
        diagStage="panel";
        var panel=ILRPanelBase.FindILRPanel<BattlePanel>();
        if(panel==null || panel.readyLayer==null)return Pending("loading","等待备战界面");
        var self=panel.readyLayer.playerSelfInfoItem;
        if(self==null || self.cardPanel==null || self.cardPanel.isDealingCards)
            return Pending("loading","等待发牌完成");
        if(CardItem.draggingCard!=null || KeYinCardItem.draggingCard!=null || self.cardPanel.IsInsertMode())
            return Pending("loading","等待牌位落定");
        var p=self.battlePlayerData;var priv=self.privateData;var s=state.Value;
        if(p==null || priv==null || p.uid!=s.Uid || p.permanentBuffTempDatas==null)
            return Pending("loading","等待当前玩家状态");
        diagStage="grid";
        var grid=self.cardPanel.GetCardGrids();var hand=PlacementApi.HandIds();
        if(grid==null || hand==null)return Pending("loading","等待牌桌");
        var cards=new List<object>();
        for(int i=0;i<8;i++){
            bool open=i<grid.Count && grid[i]!=null && grid[i].unlocked;
            var item=open?grid[i].GetCard():null;
            int id=item==null || item.cardInfo==null?0:item.cardInfo.id;
            if(open)cards.Add(id);
        }
        if(cards.Count==0)return Pending("loading","尚无开放牌位");


        diagStage="foe";
        int round=roundInfo.Value;
        var fo=ReadFoe(p,round);
            UpdateHistory(p.uid,p.characterId,round,fo);
            string originalOpponent=history.OpponentForRound(round);
            if(p.uid!=history.OwnerUid)
                originalOpponent=fo.Matched && fo.Player!=null?fo.Player.uid:null;
            var historyBoards=originalOpponent==null?null:history.Boards(originalOpponent);
        Obj previousBoard92=null;
        if(round>1)foreach(var item in history.Boards(p.uid)){
            var hb=item as Obj;
            if(hb!=null && Convert.ToInt32(hb["round"])==round-1)previousBoard92=hb;
        }
        var foeP=fo.Player;
        var prev=foeP==null?null:foeP.lastRoundData;
        List<int> foeIds=fo.Known?fo.Strategies:null;
        if(foeIds!=null){
            var filtered=new List<int>();
            foreach(int id in foeIds)if(FoeStrategyRelevant(id)&&!filtered.Contains(id))filtered.Add(id);
            foeIds=filtered;
        }
        int foeLevel=foeP==null?0:(int)foeP.level;
        int foeExtra=foeP==null?0:foeP.extraMaxHp;
        int foeLastLevel=prev==null?0:(int)prev.level;
        int foeLastExtra=prev==null?0:prev.extraMaxHp;
        string uid=(foeP==null || String.IsNullOrEmpty(foeP.uid))?"unknown":foeP.uid;
        sim.Configure(uid,round,cards.Count,foeLevel,foeExtra,foeLastLevel,foeLastExtra,foeIds);
        diagStage="build-me";

        var me=new Obj{
            {"cards",cards},{"handCards",Numbers(hand)},{"life",p.life},{"hp",p.extraMaxHp},{"exp",p.exp},
            {"sect",(int)p.sect},{"career",(int)p.career},{"characterId",p.characterId},
            {"talents",Numbers(p.talents)},{"permanentBuffs",Map(p.permanentBuffTempDatas)},
            {"talentTempDatas",Map(p.talentTempDatas)},{"talentDatas",Talents(p.talentDatas)},
            {"privateTalentDatas",Talents(priv.talentDatas)},{"resonanceFlags",Map(p.resonanceTalentFlags)},
            {"level",s.Level}};
        List<int> meIds=null;
        if(priv.xianMoData!=null){
            var mine=Choices(priv.xianMoData.strategies);
            meIds=new List<int>();
            for(int i=0;i<mine.Count;i++)meIds.Add(Convert.ToInt32(mine[i]));
            me["xianMoStrategies"]=mine;
            me["xianMoTempDatas"]=Map(priv.xianMoData.tempDatas);
        }
        if(priv.keYinData!=null)me["keyin"]=Numbers(priv.keYinData.usedCards);
        if(priv.fateStrategyData!=null)me["fate"]=Choices(priv.fateStrategyData.strategies);
        diagStage="build-foe";

        var foe=new Obj();
        if(foeP!=null){
            foe["sect"]=(int)foeP.sect;foe["career"]=(int)foeP.career;
            foe["characterId"]=foeP.characterId;foe["exp"]=foeP.exp;
            foe["talents"]=Numbers(foeP.talents??(prev==null?null:prev.talents));
            foe["talentDatas"]=Talents(foeP.talentDatas??(prev==null?null:prev.talentDatas));
            foe["talentTempDatas"]=Map(foeP.talentTempDatas??(prev==null?null:prev.talentTempDatas));
            foe["resonanceFlags"]=Map(foeP.resonanceTalentFlags);
            if(prev!=null){foe["fate"]=Numbers(prev.fateStrategies);foe["keyin"]=Numbers(prev.usedKeYinCards);}
            // Do not copy spent one-battle refinery bonuses from the previous fight.
            var buffs=Map(foeP.permanentBuffTempDatas);
            if(prev!=null && prev.permanentBuffTempDatas!=null){
                foreach(int key in new int[]{10023,10024}){
                    int value;
                    if(!buffs.ContainsKey(N(key)) && prev.permanentBuffTempDatas.TryGetValue(key,out value))
                        buffs[N(key)]=value;
                }
            }
            foe["permanentBuffs"]=buffs;
        }
        foe["level"]=sim.level;
        var deck=new Items();
        for(int i=0;i<cards.Count;i++)deck.Add(1000018);     // 化灵诀 sandbag, never the real foe deck
        foe["cards"]=deck;
        foe["hp"]=sim.estimated+5-Scenario.Base(sim.level);
        foe["life"]=100;
        // Preserve every uncontrolled strategy.  Only ids exposed in the
        // effects table are toggled by the host; 逍遥刻纹 is ignored.
        var foeStrategies=new List<int>();
        if(foeIds!=null)foreach(int id in foeIds)foeStrategies.Add(id);
        foe["xianMoStrategies"]=Numbers(foeStrategies);
        var foeTemp=new Obj();
        foreach(int id in foeStrategies){
            if(id==30003)foeTemp[N(id)]=1;                    // forced 唤雨 effect2 (恢复)
            else if(id==30023)foeTemp[N(id)]=0;               // forced 志坚 effect1 (受伤攻-1)
            else if(IsGrid(id))foeTemp[N(id)]=sim.Low(id)-1;  // default: first legal slot
            else foeTemp[N(id)]=0;
        }
        foe["xianMoTempDatas"]=foeTemp;
        diagStage="build-effects";

        var request=new Obj{{"me",me},{"foe",foe},{"round",round},{"samples",1},{"seed",1},
            {"foeKnown",true},{"foeMirror",false},{"fast",false}};

        var herbs=new Items();
        for(int i=0;i<herbKeys.Length;i++){
            int value;
            if(p.permanentBuffTempDatas.TryGetValue(herbKeys[i],out value) && value!=0)
                herbs.Add(new Obj{{"id",herbKeys[i]},{"name",herbNames[i]},{"value",value}});
        }
        var runeChoices=new Items();
        foreach(int id in Race.RuneIds)runeChoices.Add(new Obj{{"id",id},{"name",EffectNames.Get(id)}});

        var effects=new Obj{{"me",EffectSide(meIds)},{"foe",EffectSide(foeIds,true)}};
        var stats=new Obj{
            {"round",round},{"character",Hero(p.characterId)},{"career",(int)p.career},
            {"level",s.Level},{"maxHp",s.MaxHp},
            {"physique",s.TiPo},{"physiqueCap",s.TiPoMax},
            {"exp",s.Exp},{"life",s.Life}};
        string caption="当前牌位 "+N(cards.Count)+" 格开放          手牌 "+N(hand.Count)+" 张"+
            (hand.Count>12?"（仅展示前 12 张）":"");
        string source=(foeP==null)?"未匹配 · 基准":(foeIds==null?"百家未知":"百家上轮快照");
        var gameStatus=BattleManager.Instance.currentGameStatus;
        Obj debug=null;
        if(round>=1 && round<=3){
            debug=new Obj{{"round",round},{"game",gameStatus.codeId},{"beginTs",gameStatus.beginTs},
                {"selfUid",p.uid},{"foeUid",uid},{"foeStatus",fo.Status}};
            var debugPlayers=new Items();
            var allPlayers=gameStatus.battlePlayerDatas;
            if(allPlayers!=null)for(int i=0;i<allPlayers.Count;i++){
                var dp=allPlayers[i];if(dp==null)continue;
                var drow=new Obj{{"uid",dp.uid},{"characterId",dp.characterId},{"level",(int)dp.level},
                    {"life",dp.life},{"exp",dp.exp},{"extraMaxHp",dp.extraMaxHp}};
                var lr=dp.lastRoundData;
                if(lr!=null)drow["lastRound"]=new Obj{
                    {"level",(int)lr.level},{"life",lr.life},{"exp",lr.exp},{"extraMaxHp",lr.extraMaxHp},
                    {"unlockGrids",lr.unlockGrids},{"usedCards",Numbers(lr.usedCards)},
                    {"xianMoStrategies",Numbers(lr.xianMoStrategies)},{"usedKeYinCards",Numbers(lr.usedKeYinCards)},
                    {"fateStrategies",Numbers(lr.fateStrategies)},{"talents",Numbers(lr.talents)},
                    {"permanentBuffs",Map(lr.permanentBuffTempDatas)},{"talentTempDatas",Map(lr.talentTempDatas)}};
                debugPlayers.Add(drow);
            }
            debug["players"]=debugPlayers;
        }
        return new Obj{
            {"status","ready"},{"version","1.0.3"},{"request",Json.Serialize(request)},
            {"stats",stats},{"herbs",herbs},{"caption",caption},{"opponent",fo.Caption},
            {"searchSession",searchSession},{"foeBoards",fo.Matched?history.Boards(uid):null},{"foeStatus",fo.Status},{"hp",sim.estimated},{"offset",5},{"source",source},
            {"historyBoards",historyBoards},
            {"previousBoard92",previousBoard92},
            {"identity",uid+"/"+N(round)+"/"+N(cards.Count)},{"effects",effects},
            {"runeChoices",runeChoices},{"absorbRune",13020},{"handCount",hand.Count},
            {"debug",debug}
        };
    }
    string BuildPacketJson(){return Json.Serialize(BuildPacket());}
 }
}
