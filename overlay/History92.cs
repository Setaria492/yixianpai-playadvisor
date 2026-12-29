using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Yx.Shared;
using Obj=System.Collections.Generic.Dictionary<string,object>;
namespace DamageProbe {
// Public 1.0.3: read the previous actual placement from the public
// history-*.json files. This does not create or read any review records.
static class History92 {
    static string S(Obj d,string k)=>d!=null&&d.TryGetValue(k,out object x)?Convert.ToString(x):"";
    static int I(Obj d,string k)=>Int32.TryParse(S(d,k),out int x)?x:0;
    static Obj Child(Obj d,string k)=>d==null?null:Json.GetObject(d,k);
    static string D(string s)=>new string(s.Where(c=>c>='0'&&c<='9').Take(20).ToArray());
    static string Session(Obj packet){
        var s=S(packet,"searchSession");var d=Child(packet,"debug");
        if(s.Split('/').Length>=3)return s;
        if(S(d,"beginTs")!="")return S(d,"game")+"/"+S(d,"beginTs")+"/"+S(d,"selfUid");
        return "";
    }
    static int Round(Obj packet,Obj req){
        int n=I(req,"round");return n>0?n:I(Child(packet,"stats"),"round");
    }
    public static Obj Previous(string directory,string snapshot){
        try{
            var packet=Json.ParseObject(snapshot);var req=Json.ParseObject(S(packet,"request"));
            int n=Round(packet,req)-1;
            var parts=Session(packet).Split('/');
            if(n<1||parts.Length<3)return null;
            string game=D(parts[0]),begin=D(parts[1]),self=String.Join("/",parts.Skip(2));
            if(begin==""||game==""||game=="0"||self=="")return null;
            Obj found=null;
            foreach(var file in Directory.GetFiles(directory,"history-"+begin+"-*.json")){
                var h=Json.ParseObject(File.ReadAllText(file));
                if(S(h,"game")!=game||S(h,"beginTs")!=begin||S(h,"self")!=self)continue;
                var decks=Child(h,"decks");if(decks==null)continue;
                foreach(var row in (Json.GetArray(decks,self)??new List<object>()).OfType<Obj>()){
                    if(I(row,"round")!=n)continue;
                    var cards=Json.GetArray(row,"cards");if(cards==null||cards.Count==0)continue;
                    var candidate=new Obj{{"round",n},{"cards",cards},{"handCards",Json.GetArray(row,"handCards")??new List<object>()}};
                    if(found!=null&&Json.Serialize(candidate)!=Json.Serialize(found))return null;
                    found=candidate;
                }
            }
            return found;
        }catch{return null;}
    }
}
}
