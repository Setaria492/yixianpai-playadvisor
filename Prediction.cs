using System;
using System.Collections.Generic;
using System.Globalization;
using Yx.Shared;
using Obj=System.Collections.Generic.Dictionary<string,object>;
namespace DamageProbe {
 public static class Prediction {
    public static string N(int v){return v.ToString(CultureInfo.InvariantCulture);}
    public static string Request(int round, int level, Obj me){
        // Proto.Level is a hot-update enum. The native JSON API requires an Int32.
        if(level<1)throw new Exception("等待境界数据");
        me["level"]=level;
        var foe=new Obj {{"hp",40},{"level",5},{"life",100},{"cards",new List<object>{1000018}}};
        return Json.Serialize(new Obj {{"me",me},{"foe",foe},{"round",round},{"samples",1},{"seed",1},
          {"foeKnown",true},{"foeMirror",false},{"fast",false}});
    }
    public static Obj Parse(string raw){
        Obj p=Json.ParseObject(raw);
        if(p==null || !Json.GetBool(p,"ok",false))
            throw new Exception(p==null?"无响应":Json.GetString(p,"error","预测失败"));
        return p;
    }
    public static string Result(Obj p){
        var runs=Json.GetArray(p,"runs");
        if(runs!=null) for(int i=0;i<runs.Count;i++){
            Obj r=runs[i] as Obj;
            if(r==null || !Json.GetBool(r,"meFirst",false)) continue;
            Hit h=Hit.Read(r);
            string text="";
            for(int n=1;n<=h.moves;n++)text+=(n==1?"":"  /  ")+N(h.Damage(n)-h.Damage(n-1));
            return (h.lethal?"第 "+N(h.moves)+" 动击杀":"未击杀")+"    沙包余血 "+N(h.hp)+"    我方逐动伤害   "+text;
        }
        throw new Exception("没有我方先手记录");
    }
 }
}
