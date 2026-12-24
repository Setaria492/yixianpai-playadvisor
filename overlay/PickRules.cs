using System;
namespace DamageProbe {
 public sealed class PickRules {
    public int[] slots=new int[0],moves=new int[0];
    int[] must=new int[0];
    public string[] names=new string[0];
    // Rebuild each column by name and rank. A moved copy can satisfy all three columns.
    public int Rebind(string[] next,int open){
        int removed=0;
        for(int kind=1;kind<=3;kind++){
            int[] old=Group(kind),fresh=new int[next.Length];
            for(int row=1;row<=8;row++){
                for(int i=0;i<old.Length;i++){
                    if(old[i]!=row)continue;
                    int dest=-1;
                    if((kind==3 || row<=open) && i<names.Length && !String.IsNullOrEmpty(names[i])){
                        for(int j=0;j<next.Length;j++)if(fresh[j]==0 && next[j]==names[i]){dest=j;break;}
                    }
                    if(dest<0)removed++;else fresh[dest]=row;
                }
            }
            if(kind==1)must=fresh;else if(kind==2)slots=fresh;else moves=fresh;
        }
        names=next;
        return removed;
    }
    public int Option(int kind,int row,int index){
        string key=names[index];
        if(String.IsNullOrEmpty(key))return -1;
        for(int i=0;i<index;i++)if(names[i]==key)return -1;
        int free=-1;
        for(int i=index;i<names.Length;i++)if(names[i]==key){
            if(Selected(kind,row,i))return i;
            if(free<0 && Available(kind,row,i))free=i;
        }
        return free;
    }
    public int Copies(int index){
        int count=0;
        for(int i=0;i<names.Length;i++)if(names[i]==names[index])count++;
        return count;
    }
    public void Reset(int size){
        slots=new int[size];moves=new int[size];must=new int[size];
    }
    public int Count(){
        int total=0;
        for(int i=0;i<slots.Length;i++)if(must[i]!=0 || slots[i]!=0 || moves[i]!=0)total++;
        return total;
    }
    public int[] Rules(){
        var rules=new int[slots.Length];
        for(int i=0;i<slots.Length;i++)rules[i]=slots[i]!=0?slots[i]:must[i]>0?-1:0;
        return rules;
    }
    int[] Group(int kind){return kind==1?must:kind==2?slots:moves;}
    public int At(int kind,int row){
        var group=Group(kind);
        int key=kind==1?row+1:row;
        for(int i=0;i<group.Length;i++)if(group[i]==key)return i;
        return -1;
    }
    public int Must(int row){return At(1,row);}
    public int MoveCount(int row){
        int n=0;
        for(int i=0;i<moves.Length;i++)if(moves[i]==row)n++;
        return n;
    }
    public bool Selected(int kind,int row,int index){return Group(kind)[index]==(kind==1?row+1:row);}
    public bool Available(int kind,int row,int index){
        return Group(kind)[index]==0 || Selected(kind,row,index);
    }
    public void Unset(int kind,int row){
        var group=Group(kind);
        for(int i=0;i<group.Length;i++)if(Selected(kind,row,i))group[i]=0;
    }
    public void Select(int kind,int row,int index){
        if(!Available(kind,row,index))return;
        if(kind==3){moves[index]=moves[index]==row?0:row;return;}
        Unset(kind,row);
        Group(kind)[index]=kind==1?row+1:row;
    }
    public void Clear(int kind){
        if(kind==0){Reset(slots.Length);return;}
        var group=Group(kind);
        for(int i=0;i<group.Length;i++)group[i]=0;
    }
 }
}
