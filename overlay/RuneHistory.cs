using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Yx.Shared;
using Obj=System.Collections.Generic.Dictionary<string,object>;
namespace DamageProbe {
 // Scoped to one game session. Public per-round decks and opponent mappings
 // are persisted in the mod data directory.
 internal sealed class RuneHistory {
    readonly Dictionary<string,Dictionary<int,List<object>>> decks=new Dictionary<string,Dictionary<int,List<object>>>();
    readonly Dictionary<int,string> opponents=new Dictionary<int,string>();

    static bool SameRow(List<object> a,List<object> b){
        if(a==null || b==null || a.Count!=b.Count)return false;
        for(int i=0;i<a.Count;i++)if(Convert.ToInt32(a[i])!=Convert.ToInt32(b[i]))return false;
        return true;
    }

    public void RememberDeck(Proto.BattlePlayerData pub,int when){
        if(pub==null || String.IsNullOrEmpty(pub.uid) ||
            when<1 || when>round || pub.lastRoundData==null)return;
        var prev=pub.lastRoundData;
        if(prev.usedCards==null || prev.unlockGrids<1 || prev.unlockGrids>8 || prev.usedCards.Count<prev.unlockGrids)return;
        var row=new List<object>();
        for(int i=0;i<prev.unlockGrids;i++)row.Add(prev.usedCards[i]);
        bool any=false;foreach(object x in row)if(Convert.ToInt32(x)>0)any=true;
        if(!any)return;
        Dictionary<int,List<object>> list;
        if(!decks.TryGetValue(pub.uid,out list))decks[pub.uid]=list=new Dictionary<int,List<object>>();
        List<object> old;
        bool sameDeck=list.TryGetValue(when,out old) && SameRow(old,row);
        if(sameDeck)return;
        list[when]=row;
        dirty=true;
    }
    public List<object> Boards(string uid){
        var result=new List<object>();
        Dictionary<int,List<object>> list;
        if(!String.IsNullOrEmpty(uid) && decks.TryGetValue(uid,out list))
            foreach(var pair in list)if(pair.Key<=round){
                var board=new Obj{{"round",pair.Key},{"cards",pair.Value}};
                result.Add(board);
        }
        return result;
    }
    long game,beginTs,characterId;
    string self="",storeDir="",storePath="";
    int round;
    bool loaded,dirty,frozen;
    string FileName(){
        if(beginTs<=0 || characterId<=0)return "";
        return "history-"+beginTs.ToString(CultureInfo.InvariantCulture)+"-"+characterId.ToString(CultureInfo.InvariantCulture)+".json";
    }
    string DefaultFile(){
        string name=FileName();
        return name==""||String.IsNullOrEmpty(storeDir)?"":Path.Combine(storeDir,name);
    }
    string StoreFile()=>storePath;
    public string OwnerUid{get{return self;}}
    public void Clear(){
        decks.Clear();opponents.Clear();round=0;game=0;beginTs=0;characterId=0;self="";
        storeDir="";storePath="";loaded=false;dirty=false;frozen=false;
    }
    public void Begin(long match,long started,long role,string me,int current,string dir){
        // The same match can be viewed from another player's side. That
        // changes the current self/character but is still the same history
        // file, so only a real match/session change may clear or reload it.
        bool sameSession=loaded && game==match && beginTs==started && self!="";
        if(!sameSession){
            decks.Clear();opponents.Clear();round=0;loaded=false;dirty=false;storeDir="";storePath="";frozen=false;
            game=match;beginTs=started;characterId=role;self=me;
        }
        dir=dir??"";
        if(storeDir!=dir){storeDir=dir;storePath="";loaded=false;frozen=false;}
        if(!loaded && storeDir!="" && self!="" && beginTs>0 && characterId>0){
            loaded=true;
            if(game==0){
                // Practice / review starts with codeId=0 and a fresh beginTs.
                // Reuse the most recent real game's file read-only; do not create
                // a fresh history file for every review.
                string fallback=LatestRealGameFile();
                if(fallback!=""){storePath=fallback;frozen=true;LoadFrom(fallback);}
                else{storePath=DefaultFile();LoadFrom(storePath);}
            }else{
                storePath=DefaultFile();
                if(LoadFrom(storePath))dirty=true;
            }
        }
        round=current;
    }
    Obj StoreData(){
        var root=new Obj{{"version",1},{"game",game},{"beginTs",beginTs},{"characterId",characterId},{"self",self}};
        var ds=new Obj();
        foreach(var deck in decks){
            var rows=new List<object>();
            foreach(var pair in deck.Value)rows.Add(new Obj{{"round",pair.Key},{"cards",pair.Value}});
            ds[deck.Key]=rows;
        }
        root["decks"]=ds;
        var os=new Obj();
        foreach(var pair in opponents)os[pair.Key.ToString(CultureInfo.InvariantCulture)]=pair.Value;
        root["opponents"]=os;
        return root;
    }
    bool LoadFrom(string path){
        try{
            if(path=="" || !File.Exists(path))return false;
            var root=Json.ParseObject(File.ReadAllText(path));
            if(root==null || Convert.ToInt32(Json.GetNumber(root,"version",0))!=1)return false;
            // Older public builds persisted extra fields. Drop them on the next
            // normal save; the current build never reads them.
            bool legacy=root.ContainsKey("hands") || root.ContainsKey("entries") || root.ContainsKey("marks");
            bool added=false;
            var ds=Json.GetObject(root,"decks");
            if(ds!=null)foreach(var pair in ds){
                var rows=pair.Value as List<object>;if(rows==null)continue;
                Dictionary<int,List<object>> list;
                if(!decks.TryGetValue(pair.Key,out list))decks[pair.Key]=list=new Dictionary<int,List<object>>();
                foreach(object item in rows){
                    var row=item as Obj;if(row==null)continue;
                    int when=(int)Json.GetNumber(row,"round",0);
                    var cards=Json.GetArray(row,"cards");
                    if(when<1 || cards==null || list.ContainsKey(when))continue;
                    list[when]=new List<object>(cards);added=true;
                }
            }
            var os=Json.GetObject(root,"opponents");
            if(os!=null)foreach(var pair in os){
                int when;string uid=pair.Value as string;
                if(!int.TryParse(pair.Key,out when) || String.IsNullOrEmpty(uid) || opponents.ContainsKey(when))continue;
                opponents[when]=uid;added=true;
            }
            return added || legacy;
        }catch(Exception){return false;}
    }
    string LatestRealGameFile(){
        try{
            if(String.IsNullOrEmpty(storeDir) || !Directory.Exists(storeDir) || characterId<=0 || String.IsNullOrEmpty(self))return "";
            string best="";long bestTs=-1;
            foreach(string path in Directory.GetFiles(storeDir,"history-*.json")){
                if(path==StoreFile())continue;
                try{
                    var root=Json.ParseObject(File.ReadAllText(path));
                    if(root==null || Convert.ToInt32(Json.GetNumber(root,"version",0))!=1)continue;
                    long g=Convert.ToInt64(Json.GetNumber(root,"game",0));
                    long cid=Convert.ToInt64(Json.GetNumber(root,"characterId",0));
                    long started=Convert.ToInt64(Json.GetNumber(root,"beginTs",0));
                    string owner=Json.GetString(root,"self","");
                    if(g<=0 || cid!=characterId || owner!=self || started<=bestTs)continue;
                    best=path;bestTs=started;
                }catch(Exception){}
            }
            return best;
        }catch(Exception){return "";}
    }
    public void Flush(){
        if(!dirty || frozen || String.IsNullOrEmpty(storeDir))return;
        try{
            string path=StoreFile();if(path=="")return;
            Directory.CreateDirectory(storeDir);
            string tmp=path+".tmp";
            File.WriteAllText(tmp,Json.Serialize(StoreData()),new UTF8Encoding(false));
            if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
            dirty=false;
        }catch(Exception){}
    }
    public void RememberOpponent(int when,string uid){
        if(game==0 || when<1 || String.IsNullOrEmpty(uid) || uid==self)return;
        string old;
        if(opponents.TryGetValue(when,out old) && old==uid)return;
        opponents[when]=uid;dirty=true;
    }
    public string OpponentForRound(int when){
        string uid;
        return opponents.TryGetValue(when,out uid)?uid:null;
    }
    public void Capture(Proto.AllBattleResults results){
        if(results==null || results.battleResults==null)return;
        for(int i=0;i<results.battleResults.Count;i++)Capture(results.battleResults[i]);
    }
    public void Capture(Proto.BattleResult result){
        if(result==null || result.round<1 || result.round>round ||
           result.p1==null || result.p2==null || String.IsNullOrEmpty(self))return;
        var a=result.p1.publicData;var b=result.p2.publicData;
        if(a==null || b==null || a.uid==b.uid)return;
        Remember(result.p1,b.uid,result.round);
        Remember(result.p2,a.uid,result.round);
    }
    void Remember(Proto.PlayerData player,string opponent,int when){
        var pub=player.publicData;
        if(String.IsNullOrEmpty(pub.uid) || String.IsNullOrEmpty(opponent))return;
        RememberDeck(pub,when);
        // Public build records public decks only. Do not read another
        // player's private data.
    }
 }
}
