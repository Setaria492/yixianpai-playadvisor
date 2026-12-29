using System;
using System.Linq;
using System.Collections.Generic;
using Obj=System.Collections.Generic.Dictionary<string,object>;
using Yx.Shared;
namespace DamageProbe {
 // V90 consumes only retained simulation steps, never the actual replay or score inputs.
 public static class Tags90 {
  public struct Step {
   public int turn,card,slot,dmg,hp,foe,def; public bool enemy;
   public int At=> (turn+1)/2;
  }
  public static Step[][] Capture(List<Obj> runs){
   try{
    var result=new Step[runs.Count][];
    for(int i=0;i<runs.Count;i++){
     var r=runs[i];if(Json.GetBool(r,"random",false))return null;
     var steps=Json.GetArray(r,"steps");var a=new Step[steps.Count];int n=0;
     foreach(Obj s in steps){
      int c=(int)Json.GetNumber(s,"card",-1);if(c<0)continue;
      a[n++]=new Step{turn=(int)Json.GetNumber(s,"turn",0),enemy=Json.GetString(s,"actor","")=="R",card=c,
       slot=(int)Json.GetNumber(s,"slot",0),dmg=(int)Json.GetNumber(s,"damage",0),
       hp=(int)Json.GetNumber(s,"myHp",0),foe=(int)Json.GetNumber(s,"foeHp",0),def=(int)Json.GetNumber(s,"foeDef",0)};
     }
     Array.Resize(ref a,n);result[i]=a;
    }
    return result;
   }catch{return null;}
  }
  public sealed class Pair {public Step[][] a,b;public int delta;public int[] board;}
  // Only a rank whose own description contains a disruptive effect is eligible.
  // Conditional effects describe a play, not proof that a debuff landed.
  public static bool Disrupts(Obj info){
   if(info==null)return false;
   var n=Json.GetString(info,"n","");var d=Json.GetString(info,"ds","");
   if(n==""||n.Contains("困仙")||d.Contains("[炼化]")||d.Contains("[使用]"))return false;
   foreach(string line in d.Replace("\\n","\n").Split('\n')){
    bool foe=line.Contains("对方")||line.Contains("对手")||line.Contains("双方");
    if(line.Contains("施加")&&!line.Contains("向自身施加")&&!line.Contains("对自身施加"))return true;
    if(!foe)continue;
    if(line.Contains("跳过")||line.Contains("无法行动")||line.Contains("无法加生命")||
       line.Contains("不能行动")||line.Contains("不能再动")||line.Contains("无法恢复生命"))return true;
    if(line.Contains("灵气")&&(line.Contains("减半")||line.Contains("灵气减")||line.Contains("[灵气]减")||
       line.Contains("对方减")||line.Contains("双方减")||line.Contains("吸取对方")))return true;
    if(line.Contains("转移")&&(line.Contains("给对方")||line.Contains("到对方")))return true;
    if((line.Contains("双方加")||line.Contains("双方各加")||line.Contains("对方加")||line.Contains("双方就加"))&&
       new[]{"[内伤]","[外伤]","[破绽]","[虚弱]","[困缚]","[减攻]","[蛇影]","[负面状态]"}.Any(s=>line.Contains(s)))return true;
   }
   return false;
  }
  static string At(int t)=>"第"+t+"动";
  public sealed class Timing {
   readonly Dictionary<int,double> peaks=new Dictionary<int,double>();
   readonly Dictionary<string,Dictionary<int,double>> acts=new Dictionary<string,Dictionary<int,double>>();
   static void Vote(Dictionary<int,double> votes,int k,double w){
    votes.TryGetValue(k,out double n);votes[k]=n+w;
   }
   static int Stable(Dictionary<int,double> votes){
    foreach(var v in votes)if(v.Value>.50000001)return v.Key;return 0;
   }
   public void Add(Hit h,double weight,Func<int,string> control){
    if(h==null||h.random||weight<=0)return;
    var seen=new HashSet<string>();
    int peak=0,max=0;bool tie=false;
    for(int i=1;i<=Math.Min(10,h.moves);i++){
     int dmg=h.Damage(i)-h.Damage(i-1);
     if(dmg>max){max=dmg;peak=i;tie=false;}else if(dmg==max)tie=true;
    }
    if(!tie&&max>0)Vote(peaks,peak,weight);
    for(int i=0;i<h.played.Count;i++){
     var n=control(h.played[i]);if(String.IsNullOrEmpty(n)||!seen.Add(n))continue;
     if(!acts.TryGetValue(n,out var votes))acts[n]=votes=new Dictionary<int,double>();
     Vote(votes,h.playedAt[i],weight);
    }
   }
   public IEnumerable<string> Text(Timing primary){
    var moves=new List<Tuple<int,int,string>>();
    foreach(var a in acts){
     int t=Stable(a.Value);if(t==0)continue;
     int prior=primary!=null&&primary.acts.TryGetValue(a.Key,out var old)?Stable(old):0;
     if(prior==t)continue;
     string n=a.Key;
     string msg=prior>0?"我方「"+n+"」"+(t>prior?"后移到":"提前到")+At(t):"我方"+At(t)+"出「"+n+"」";
     moves.Add(Tuple.Create((n.Contains("藤")||n=="星弈•断")?0:1,t,msg));
    }
    var move=moves.OrderBy(x=>x.Item1).ThenBy(x=>x.Item2).FirstOrDefault();
    if(move!=null)yield return move.Item3;
    int peak=Stable(peaks);if(peak>0)yield return At(peak)+"爆发";
   }
  }
  // Relative defence and interruption cues use the existing simulated traces.
  static string Defence(Step[] a,Step[] b,Obj db,int[] primary){
   string Name(Step s)=>Json.GetString(Json.GetObject(db,s.card.ToString())??new Obj(),"n","");
   if(a.Length==0||b.Length==0)return null;
   var cut=a.FirstOrDefault(x=>x.enemy&&Name(x)=="星弈•断");
   var other=b.FirstOrDefault(x=>x.enemy&&Name(x)=="星弈•断");
   if(cut.turn>0&&other.turn>0){
    int before=a.Where(x=>!x.enemy&&x.turn<cut.turn&&x.slot>0).Select(x=>x.slot).LastOrDefault();
    int after=a.Where(x=>!x.enemy&&x.turn==cut.turn+1&&x.slot>0).Select(x=>x.slot).FirstOrDefault();
    string skip=before>0&&before<primary.Length&&after==before+2?Name(new Step{card=primary[before]}):"";
    foreach(string n in new[]{"崩拳•闪击","崩灭心法","百杀破境掌"}){
     int pos=a.Where(x=>!x.enemy&&Name(x)==n).Select(x=>x.turn).FirstOrDefault();
     int next=b.Where(x=>!x.enemy&&Name(x)==n).Select(x=>x.turn).FirstOrDefault();
     if(skip==n&&next>0)return "遇「星弈•断」时保住「"+n+"」";
     if(pos>=cut.turn&&next>0&&next<other.turn)return "抢在「星弈•断」前打出「"+n+"」";
    }
   }
   var end=a.Last();
   if(end.enemy&&end.hp<=0&&end.dmg>0&&b.Last().turn>end.turn)return "有机会撑过对手"+At(end.At);
   return null;
  }
  public static string[] Describe(IEnumerable<Pair> inputs,Obj db,string[] prior,int[] primary){
   var output=new List<string>(prior??new string[0]);
   var votes=new Dictionary<string,int>();
   foreach(var group in inputs.GroupBy(p=>string.Join("/",p.board))){
    if(!group.Any(p=>p.delta>0)||group.Any(p=>p.delta<0))continue;
    string tag=null;bool valid=true;
    foreach(var p in group){
     if(p.a==null||p.b==null||p.a.Length!=p.b.Length||p.a.Length==0){valid=false;break;}
     for(int i=0;i<p.a.Length;i++){
      var text=Defence(p.a[i],p.b[i],db,primary);
      if(text==null||tag!=null&&tag!=text){valid=false;break;}
      tag=text;
     }
     if(!valid)break;
    }
    if(valid&&tag!=null){votes.TryGetValue(tag,out int count);votes[tag]=count+1;}
   }
   var best=votes.Where(v=>v.Value>=3).OrderByDescending(v=>v.Value).FirstOrDefault();
   if(best.Key!=null)output.Add(best.Key);
   return output.ToArray();
  }
 }
}
