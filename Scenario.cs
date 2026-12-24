using System;
using System.Collections.Generic;
using Yx.Shared;
using Obj=System.Collections.Generic.Dictionary<string,object>;
using Items=System.Collections.Generic.List<object>;
using static DamageProbe.Prediction;
namespace DamageProbe {
 public sealed class Scenario {
    public readonly List<int> effects=new List<int>();
    public readonly Dictionary<int,int> values=new Dictionary<int,int>();
    public int slots,estimated,offset=5,level,round;
    public string identity="",source="";
    public bool soundKnown;
    public int Hp {get{return Math.Max(1,estimated+offset);}}
    public static int Realm(int n){return n>=11?5:n>=8?4:n>=5?3:n>=3?2:1;}
    public static int Base(int lv){return lv==6?100:lv==5?75:lv==4?62:lv==3?52:lv==2?45:40;}
    public int Low(int id){
        if(id==13008)return Math.Max(1,slots-5);
        if(id==13021)return Math.Max(1,slots-1);
        if(id==5012)return 2;
        return 1;
    }
    public int High(int id){
        if(id==13022 || id==13023)return Math.Min(6,slots);
        if(id==5014)return slots-1;
        return slots;
    }
    public bool Grid(int id){return EffectNames.Get(id).EndsWith("刻纹");}
    public bool Configure(string uid,int n,int count,int currentLevel,int extra,int lastLevel,int lastExtra,List<int> owned){
        string key=uid+"/"+N(n)+"/"+N(count);
        if(owned!=null)for(int i=0;i<owned.Count;i++)key+="/"+N(owned[i]);
        bool changed=identity!=key;
        round=n;slots=count;
        level=Math.Max(Realm(n),Math.Max(currentLevel,lastLevel));
        int natural=Math.Max(0,n-1)*2;
        int bonus=lastLevel>0?Math.Max(extra,lastExtra+2):currentLevel>0?extra:natural;
        estimated=Base(level)+bonus;
        if(uid=="demo"){level=5;estimated=115;}
        if(!changed)return false;
        if(!identity.StartsWith(uid+"/"+N(n)+"/")){
            values.Clear();offset=uid=="demo"?0:5;
        }
        identity=key;
        effects.Clear();effects.Add(1005);
        soundKnown=owned!=null && owned.Contains(1005);
        if(!values.ContainsKey(1005))values[1005]=0;
        if(owned!=null)for(int i=0;i<owned.Count;i++){
            int id=owned[i];
            if(EffectNames.Get(id)=="" || effects.Contains(id))continue;
            effects.Add(id);
            if(!values.ContainsKey(id))values[id]=1;
            if(Grid(id))values[id]=Math.Max(Low(id),Math.Min(High(id),values[id]));
        }
        return true;
    }
    internal static void Sound(Obj side,bool active){
        var ids=Json.GetArray(side,"xianMoStrategies")??new Items();
        for(int i=ids.Count-1;i>=0;i--)if(Convert.ToInt32(ids[i])==1005)ids.RemoveAt(i);
        if(active)ids.Add(1005);
        side["xianMoStrategies"]=ids;
        var temp=Json.GetObject(side,"xianMoTempDatas")??new Obj();
        temp.Remove("1005");
        if(active)temp["1005"]=0;
        side["xianMoTempDatas"]=temp;
    }
    public string Input(Obj me,Obj foe,int mine){
        if(mine<1)throw new Exception("等待境界数据");
        me["level"]=mine;
        var deck=new Items();
        for(int i=0;i<slots;i++)deck.Add(1000018);
        foe["cards"]=deck;foe["level"]=level;foe["hp"]=Hp-Base(level);foe["life"]=100;
        var ids=new Items();var temp=new Obj();
        for(int i=1;i<effects.Count;i++){
            int id=effects[i];
            if(values[id]==0)continue;
            ids.Add(id);temp[N(id)]=Grid(id)?values[id]-1:0;
        }
        foe["xianMoStrategies"]=ids;foe["xianMoTempDatas"]=temp;
        Sound(foe,values[1005]>=1);
        Sound(me,values[1005]==2);
        return Json.Serialize(new Obj{{"me",me},{"foe",foe},{"round",round},{"samples",1},{"seed",1},
            {"foeKnown",true},{"foeMirror",false},{"fast",false}});
    }
 }
}
