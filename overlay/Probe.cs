using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using Yx.ModSdk;
using Yx.ModSdk.Game;
using Yx.ModSdk.Unity;
using Yx.Shared;
using Obj=System.Collections.Generic.Dictionary<string,object>;

namespace DamageProbe {
    // Public 1.0.4 entry: read-only snapshot publisher and independent WebView2
    // host lifetime. It never modifies the game board.
 public sealed partial class Probe:YxMod {
    const float SnapshotInterval=0.30f;
    float nextRefresh;
    bool disabled,hostOpen;
    string dataDir="",battleFile="",lastPacket="",diagStage="";
    public override void OnLoad(ModContext ctx){
        if(!ctx.Input.RegisterHotkey("toggle","Ctrl+Alt+Z",ToggleWindow))
            ctx.Log.Warn("Ctrl+Alt+Z 已占用");
        ctx.Log.Info("DamageProbe 1.0.4 ready");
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
            }
            hostOpen=dataDir!="";
            nextRefresh=0;
        }catch(Exception e){Context.Log.Warn("悬浮窗 "+e.Message);}
    }
    public override void OnUpdate(){
        if(disabled)return;
        float now=Time.realtimeSinceStartup;
        if(now<nextRefresh)return;
        nextRefresh=now+SnapshotInterval;
        Publish();
    }
    public override void OnDisable(){
        disabled=true;
        hostOpen=false;
        try{
            if(Context!=null && Context.Native!=null && Context.Native.IsAvailable("drawer"))
                Context.Native.Call("drawer","overlay_close","{}",delegate(string unused){});
        }catch(Exception e){try{Context.Log.Warn("悬浮窗关闭失败 "+e.Message);}catch{}}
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
 }
}
