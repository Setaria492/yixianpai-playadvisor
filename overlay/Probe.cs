using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using Yx.ModSdk;
using Yx.ModSdk.Game;
using Yx.ModSdk.Unity;
using Yx.Shared;
using Obj=System.Collections.Generic.Dictionary<string,object>;

namespace DamageProbe {
    // Formal 1.0.3 entry: snapshot publisher, one-click board placement (via the
 // SDK PlacementApi), and independent WebView2 host lifetime.
 public sealed partial class Probe:YxMod {
    const float SnapshotInterval=0.30f;
    float nextRefresh;
    bool disabled,hostOpen;
    string dataDir="",battleFile="",lastPacket="",diagStage="";
    // One-click placement: the WebView host drops place-request.json in the
    // shared data directory; a single request is applied one SDK step at a time.
    string placeId="";int[] placeTarget=null;bool placing,placeValidated;
    float placeStart,placeNextStep,placeLastAction;string placeSig="",placeLastActionSig="";int placeOps;
    public override void OnLoad(ModContext ctx){
        if(!ctx.Input.RegisterHotkey("toggle","Ctrl+Alt+Z",ToggleWindow))
            ctx.Log.Warn("Ctrl+Alt+Z 已占用");
        ctx.Log.Info("DamageProbe 1.0.3 ready");
        try{CardUi.EnsureCardPool();}catch{}
        if(ctx.Native==null || !ctx.Native.IsAvailable("drawer")){
            ctx.Log.Warn("drawer 原生库不可用，独立悬浮窗未启动");
            return;
        }
        StartHost();
    }
    void StartHost(){
        try{Context.Native.Call("drawer","overlay_open","{}",Opened);}
        catch(Exception e){Context.Log.Warn("悬浮窗启动失败 "+e.Message);}
    }
    void ToggleWindow(){
        if(disabled)return;
        if(Context.Native==null || !Context.Native.IsAvailable("drawer"))return;
        try{Context.Native.Call("drawer","overlay_toggle","{}",Opened);}
        catch(Exception e){Context.Log.Warn("悬浮窗切换失败 "+e.Message);}
    }
    void Opened(string raw){
        if(disabled)return;
        try{
            var reply=Json.ParseObject(raw);
            if(!Json.GetBool(reply,"ok",false))
                throw new Exception(Json.GetString(reply,"error","打开失败"));
            string dir=Json.GetString(reply,"dataDir","");
            if(dir!="" && dir!=dataDir){
                dataDir=dir;
                battleFile=Path.Combine(dir,"battle.json");
                lastPacket="";
                placing=false;placeId="";placeTarget=null;
                try{File.Delete(Path.Combine(dir,"place-request.json"));File.Delete(Path.Combine(dir,"place-result.json"));}catch{}
                CleanLegacyCapture(dir);
                CleanLegacyHistory(dir);
            }
            hostOpen=dataDir!="";
            nextRefresh=0;
        }catch(Exception e){Context.Log.Warn("悬浮窗 "+e.Message);}
    }
    public override void OnUpdate(){
        if(disabled)return;
        float now=Time.realtimeSinceStartup;
        if(hostOpen){
            if(!placing)ReadPlacementCommand(now);
            if(placing)StepPlacement(now);
        }
        if(now<nextRefresh)return;
        nextRefresh=now+SnapshotInterval;
        Publish();
    }
    public override void OnDisable(){
        disabled=true;
        hostOpen=false;
        placing=false;placeId="";placeTarget=null;
        try{
            if(Context!=null && Context.Native!=null && Context.Native.IsAvailable("drawer"))
                Context.Native.Call("drawer","overlay_close","{}",delegate(string unused){});
        }catch(Exception e){try{Context.Log.Warn("悬浮窗关闭失败 "+e.Message);}catch{}}
    }
    static string PlaceSig(List<int> ids,List<int> hand){return string.Join(",",ids)+"/"+string.Join(",",hand);}
    void FinishPlacement(bool ok,string message){
        string id=placeId;
        placeId="";placing=false;placeTarget=null;
        try{
            string path=Path.Combine(dataDir,"place-result.json"),tmp=path+".tmp";
            File.WriteAllText(tmp,Json.Serialize(new Obj{{"id",id},{"ok",ok},{"message",message}}),new UTF8Encoding(false));
            if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
        }catch{}
        try{Context.Log.Info("DamageProbe place "+(ok?"ok":"fail")+" "+message);}catch{}
    }
    void ReadPlacementCommand(float now){
        if(placing || string.IsNullOrEmpty(dataDir))return;
        string path=Path.Combine(dataDir,"place-request.json");
        if(!File.Exists(path))return;
        string raw;
        try{raw=File.ReadAllText(path);}catch{return;}
        Obj cmd=null;string id="";
        try{
            cmd=Json.ParseObject(raw);id=Json.GetString(cmd,"id","");
            var arr=Json.GetArray(cmd,"cards");
            if(id=="" || arr==null || arr.Count==0 || arr.Count>8)throw new Exception("摆牌请求无效");
            var target=new int[arr.Count];
            for(int i=0;i<arr.Count;i++)target[i]=Convert.ToInt32(arr[i]);
            File.Delete(path);
            placeId=id;placeTarget=target;placing=true;placeValidated=false;placeOps=0;
            placeStart=now;placeNextStep=now;placeLastAction=0;placeLastActionSig="";placeSig="";
                try{Context.Log.Info("DamageProbe place start "+id.ToString(CultureInfo.InvariantCulture)+" "+string.Join(",",target));}catch{}
        }catch(Exception e){
            try{File.Delete(path);}catch{}
            placeId=id;
            FinishPlacement(false,"摆牌请求无效："+e.Message);
        }
    }
    bool TryReadPlaceBoard(out List<int> open,out List<int> ids,out List<int> hand){
        open=new List<int>();ids=new List<int>();hand=null;
        try{
            if(SceneDetector.Detect()!=GameScene.Placement || SceneDetector.IsObserver())return false;
            var panel=ILRPanelBase.FindILRPanel<BattlePanel>();
            if(panel==null || panel.readyLayer==null)return false;
            var self=panel.readyLayer.playerSelfInfoItem;
            if(self==null || self.cardPanel==null || self.cardPanel.isDealingCards)return false;
            if(CardItem.draggingCard!=null || KeYinCardItem.draggingCard!=null || self.cardPanel.IsInsertMode())return false;
            var grid=self.cardPanel.GetCardGrids();var h=PlacementApi.HandIds();
            if(grid==null || h==null)return false;
            for(int i=0;i<grid.Count;i++){
                if(grid[i]==null || !grid[i].unlocked)continue;
                var item=grid[i].GetCard();
                int id=item==null || item.cardInfo==null?0:item.cardInfo.id;
                open.Add(i);ids.Add(id);
            }
            hand=h;
            return true;
        }catch{return false;}
    }
    void StepPlacement(float now){
        if(!placing)return;
        if(now<placeNextStep)return;
        if(now-placeStart>15f){FinishPlacement(false,"摆牌超时");return;}
        List<int> open,ids,hand;
        if(!TryReadPlaceBoard(out open,out ids,out hand)){
            if(placeValidated || now-placeStart>2.5f)FinishPlacement(false,"当前不在可摆牌的备战界面");
            return;
        }
        if(!placeValidated){
            if(placeTarget==null || open.Count!=placeTarget.Length){FinishPlacement(false,"当前牌位与方案不一致，请重新计算");return;}
            var counts=new Dictionary<int,int>();
            foreach(int id in ids)if(id>0)counts[id]=counts.ContainsKey(id)?counts[id]+1:1;
            foreach(int id in hand)if(id>0)counts[id]=counts.ContainsKey(id)?counts[id]+1:1;
            foreach(int id in placeTarget)if(id>0){int c;if(!counts.TryGetValue(id,out c)||c<=0){FinishPlacement(false,"牌池已变化，请重新计算");return;}counts[id]=c-1;}
            placeValidated=true;placeSig=PlaceSig(ids,hand);placeLastActionSig="";
        }
        string sig=PlaceSig(ids,hand);
        bool same=true;
        for(int i=0;i<placeTarget.Length;i++)if(ids[i]!=placeTarget[i]){same=false;break;}
        if(same){FinishPlacement(true,"已按当前方案摆好");return;}
        if(placeLastActionSig==sig){
            if(now-placeLastAction<1.5f)return;
            FinishPlacement(false,"卡牌移动未生效");return;
        }
        if(placeOps>=40){FinishPlacement(false,"摆牌步骤过多，已停止");return;}
        // Remove conflicting cards first.  Never drop a card on an occupied slot:
        // that would merge two same-id cards in the game.
        for(int i=0;i<ids.Count;i++){
            if(ids[i]!=placeTarget[i] && ids[i]!=0){
                var r=PlacementApi.Unplace(open[i]);
                if(!r.Ok){
                    if(r.Error!=null && (r.Error.Contains("动画") || r.Error.Contains("正在播放"))){placeNextStep=now+0.02f;return;}
                    FinishPlacement(false,"收回第 "+(i+1).ToString(CultureInfo.InvariantCulture)+" 格失败："+r.Error);return;
                }
                placeLastActionSig=sig;placeLastAction=now;placeNextStep=now+0.02f;placeOps++;
                return;
            }
        }
        // Then fill the emptied target slots from hand.
        for(int i=0;i<ids.Count;i++){
            if(ids[i]!=placeTarget[i]){
                int id=placeTarget[i];if(id==0)continue;
                int hi=-1;for(int k=0;k<hand.Count;k++)if(hand[k]==id){hi=k;break;}
                if(hi<0){FinishPlacement(false,"手牌中找不到所需卡牌");return;}
                var r=PlacementApi.Move(hi,open[i]);
                if(!r.Ok){
                    // The previous card can still be playing its move animation;
                    // this is transient.  Keep trying on the next frames instead
                    // of stopping after one card.
                    if(r.Error!=null && (r.Error.Contains("动画") || r.Error.Contains("正在播放"))){placeNextStep=now+0.02f;return;}
                    FinishPlacement(false,"摆放第 "+(i+1).ToString(CultureInfo.InvariantCulture)+" 格失败："+r.Error);return;
                }
                placeLastActionSig=sig;placeLastAction=now;placeNextStep=now+0.02f;placeOps++;
                return;
            }
        }
        FinishPlacement(false,"无法继续摆牌");
    }
    void Publish(){
        string packet;
        try{packet=BuildPacketJson();}
        catch(Exception ex){
            string detail=ex.GetType().Name+": "+ex.Message+" @["+diagStage+"]\n"+ex.StackTrace;
            packet=Json.Serialize(new Obj{{"status","error"},{"message",detail}});
        }
        if(packet==lastPacket || battleFile=="")return;
        if(packet.StartsWith("{\"status\":\"error\"")){
            try{Context.Log.Warn("snapshot error "+packet);}catch{}
        }
        try{
            string temp=battleFile+".tmp";
            File.WriteAllText(temp,packet,new UTF8Encoding(false));
            if(File.Exists(battleFile))File.Replace(temp,battleFile,null);
            else File.Move(temp,battleFile);
            lastPacket=packet;
        }catch(Exception e){
            // A host read or another write can briefly hold the file.  Retry on
            // the next tick instead of spamming the game log every frame.
            try{Context.Log.Warn("悬浮窗同步失败 "+e.Message);}catch{}
        }
    }
    // 1.0.3 upgrade migration: remove debug snapshots left by older builds.
    // TODO(1.0.4): remove this method and its call in Opened().
    void CleanLegacyCapture(string dir){
        try{
            string path=Path.Combine(dir,"capture");
            if(Directory.Exists(path))Directory.Delete(path,true);
        }catch(Exception e){
            try{Context.Log.Warn("旧快照清理失败 "+e.Message);}catch{}
        }
    }
    // 1.0.3 upgrade migration: public builds no longer write history-*.json.
    // TODO(1.0.4): remove this method and its call in Opened().
    void CleanLegacyHistory(string dir){
        try{
            foreach(string file in Directory.GetFiles(dir,"history-*.json"))
                File.Delete(file);
            foreach(string file in Directory.GetFiles(dir,"history-*.json.tmp"))
                File.Delete(file);
        }catch(Exception e){
            try{Context.Log.Warn("旧历史清理失败 "+e.Message);}catch{}
        }
    }
 }
}
