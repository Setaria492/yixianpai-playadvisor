using System;
using System.Linq;
using System.Collections.Generic;
namespace DamageProbe {
 // Presentation only. Outcomes are the final, already evaluated columns.
 public static class Bet87 {
    public static string[] Describe(int[][] boards,int[] delta,Func<int,string> name,Func<int,int,int> turn=null){
        int plus=delta.Count(x=>x>0), minus=delta.Count(x=>x<0);
        var tags=new List<string>();
        var features=new Dictionary<Tuple<int,int>,int[]>();

        for(int i=0;i<delta.Length;i++){
            int side=1+delta[i];

            var board=boards[i];
            for(int j=0;j<board.Length;j++){
                if(board[j]<=0||string.IsNullOrWhiteSpace(name(board[j])))continue;
                var k=Tuple.Create(j,board[j]);
                if(!features.TryGetValue(k,out var row))features[k]=row=new int[3];
                row[side]++;
            }
        }
        string Clue(int sign,int n,bool allowTime=true){
            if(n==0)return null;
            int side=1+sign;
            var options=features.Where(p=>p.Value[2-side]==0 && p.Value[side]>=3 &&
                20*p.Value[side]>=7*n && p.Value[side]>=p.Value[1])
                .OrderByDescending(p=>p.Value[side]).ThenBy(p=>p.Value[1])
                .ThenBy(p=>p.Key.Item1).ThenBy(p=>p.Key.Item2);
            foreach(var p in options){
                string card=name(p.Key.Item2);
                if(String.IsNullOrWhiteSpace(card)||card.Contains("困仙"))continue;
                int slot=p.Key.Item1;
                if(allowTime && turn!=null){
                    // Only the first use of this exact slot counts. Missing or split timings
                    // remain in the denominator, so early endings cannot inflate confidence.
                    var votes=new Dictionary<int,int>();
                    for(int i=0;i<delta.Length;i++){
                        if(delta[i]!=sign || slot>=boards[i].Length || boards[i][slot]!=p.Key.Item2)continue;
                        int at=turn(i,slot);
                        if(at<=0)continue;
                        votes.TryGetValue(at,out int old);
                        votes[at]=old+1;
                        if(old+1>=3 && (old+1)*2>p.Value[side])return "第"+at+"动出「"+card+"」";
                    }
                }
                return "第"+(slot+1)+"格放「"+card+"」";
            }
            return null;
        }
        string bet=Clue(1,plus), risk=Clue(-1,minus);
        if(bet!=null && bet==risk){
            bet=Clue(1,plus,false);risk=Clue(-1,minus,false);
            if(bet==risk){bet=null;risk=null;}
        }
        if(bet!=null)tags.Add("赌对手"+bet);
        if(risk!=null)tags.Add("对手"+risk+"时综合占优");
        return tags.ToArray();
    }
 }
}
