using System;
using System.Collections.Generic;
using Yx.Shared;
using Obj=System.Collections.Generic.Dictionary<string,object>;
namespace DamageProbe {
 // Scoped to one game session. Public per-round decks and opponent mappings
 // live only in memory in 1.0.3; no history-*.json files are written.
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
        if(list.TryGetValue(when,out old) && SameRow(old,row))return;
        list[when]=row;
    }
    public List<object> Boards(string uid){
        var result=new List<object>();
        Dictionary<int,List<object>> list;
        if(!String.IsNullOrEmpty(uid) && decks.TryGetValue(uid,out list))
            foreach(var pair in list)if(pair.Key<=round){
                result.Add(new Obj{{"round",pair.Key},{"cards",new List<object>(pair.Value)}});
        }
        return result;
    }
    long game,beginTs,characterId;
    string self="";
    int round;
    bool loaded;
    public string OwnerUid{get{return self;}}
    public void Clear(){
        decks.Clear();opponents.Clear();round=0;game=0;beginTs=0;characterId=0;self="";loaded=false;
    }
    public void Begin(long match,long started,long role,string me,int current,string dir){
        bool sameSession=loaded && game==match && beginTs==started && self!="";
        if(!sameSession){
            decks.Clear();opponents.Clear();round=0;
            game=match;beginTs=started;characterId=role;self=me;loaded=true;
        }
        round=current;
    }
    // Public 1.0.3 no longer writes history-*.json.
    // TODO(1.0.4): remove Flush() and the unused dir argument from Begin().
    public void Flush(){}
    public void RememberOpponent(int when,string uid){
        if(game==0 || when<1 || String.IsNullOrEmpty(uid) || uid==self)return;
        opponents[when]=uid;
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
    }
 }
}
