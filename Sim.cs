using System;
using System.Collections.Generic;
using Yx.Shared;
using Obj=System.Collections.Generic.Dictionary<string,object>;
using Items=System.Collections.Generic.List<object>;

namespace DamageProbe {
	// Public 1.0.4 only evaluates a fixed player board.  These types describe the
	// battle mode selected by the player and parse one native prediction result;
	// the public build contains no candidate-search or placement code.
	public static class BattleMode {
		public const int Count=12;
		public static bool Defense(int key)=>key%4==1;
		public static bool Song(int key)=>key%4==2;
		public static bool Dream(int key)=>key%4==3;
		public static bool First(int key)=>key/4==1;
		public static bool Last(int key)=>key/4==2;
	}
	internal static class SimRules {
		public static readonly int[] RuneIds={5001,13023,13022,13008,13021,13007,13015,13009,13002,13004,13019,13005,13014,13017};
		public static bool IsSong(int id){return id==5000015 || id==5010015 || id==5020015;}
		public static bool HasSong(Items row){
			if(row==null)return false;
			foreach(object x in row)if(IsSong(Convert.ToInt32(x)))return true;
			return false;
		}
	}
	public sealed class Hit {
		public int moves,turn,endMove,hp=0,lifeLoss=0,tiPoGain;
		public readonly List<int> runeTurns=new List<int>();
		public readonly List<int> originalSlots=new List<int>();
		public readonly List<int> physique=new List<int>();
		public readonly List<int> dealt=new List<int>();
		public readonly List<int> played=new List<int>();
		public readonly List<int> playedAt=new List<int>();
		public readonly int[] cumulative=new int[11];
		public bool lethal,random,won;
		public int CountAt(int move,int id){
			int count=0;
			for(int i=0;i<played.Count;i++)if(playedAt[i]==move && played[i]==id)count++;
			return count;
		}
		public int Damage(int horizon){return cumulative[Math.Min(moves,horizon)];}
		public static Hit Read(Obj r){
			var hit=new Hit();
			hit.tiPoGain=(int)Json.GetNumber(r,"tiPoGain",0);
			hit.random=Json.GetBool(r,"random",false);
			var steps=Json.GetArray(r,"steps");
			if(steps==null)throw new Exception("缺少战斗记录");
			bool ours=false,down=false;int lastTurn=-1;
			for(int i=0;i<steps.Count;i++){
				var s=(Obj)steps[i];
				bool left=Json.GetString(s,"actor","")=="L";
				int id=(int)Json.GetNumber(s,"card",-1);
				if(left){
					int turn=(int)Json.GetNumber(s,"turn",0);
					// Re-actions in one turn share the turn number; an empty
					// subtotal still marks one of our turns.
					if(hit.moves==0 || turn!=lastTurn){
						if(hit.moves==10)break;
						lastTurn=turn;hit.moves++;
						hit.cumulative[hit.moves]=hit.cumulative[hit.moves-1];
					}
					var runes=Json.GetArray(s,"runes");
					if(runes!=null)foreach(var rune in runes)hit.runeTurns.Add(Convert.ToInt32(rune)*100+hit.moves);
					if(id!=-1){
						hit.originalSlots.Add((int)Json.GetNumber(s,"slot",-1));
						hit.physique.Add((int)Json.GetNumber(s,"tiPo",0));
						hit.dealt.Add((int)Json.GetNumber(s,"damage",0));
						hit.played.Add(id);hit.playedAt.Add(hit.moves);
						hit.cumulative[hit.moves]+=(int)Json.GetNumber(s,"damage",0);
					}
				}
				hit.hp=(int)Json.GetNumber(s,"foeHp",0);
				if(hit.hp<=0 && !down){
					ours=left && hit.moves>0;
					hit.turn=(int)Json.GetNumber(s,"turn",0);
				}
				down=hit.hp<=0;
				if(!down)ours=false;
			}
			// Full-battle action turns for both sides. Re-actions and empty turns
			// still count once per actor. This is not cut at the 10-move display.
			var leftTurns=new HashSet<int>();
			var rightTurns=new HashSet<int>();
			for(int i=0;i<steps.Count;i++){
				var s=(Obj)steps[i];
				int turn=(int)Json.GetNumber(s,"turn",0);
				if(turn<=0)continue;
				string actor=Json.GetString(s,"actor","");
				if(actor=="L")leftTurns.Add(turn);
				else if(actor=="R")rightTurns.Add(turn);
			}
			hit.endMove=Math.Max(leftTurns.Count,rightTurns.Count);
			hit.won=Json.GetString(r,"winner","")=="L";
			hit.lethal=ours && hit.won;
			var life=Json.GetObject(r,"life")??new Obj();
			hit.lifeLoss=hit.won?0:(int)Json.GetNumber(life,"loss",0);
			return hit;
		}
	}
	public sealed class Plan {
		public Items cards;
		public Hit first,last;
		public int mode;
		public bool valid=true;
		public int Deadline(){return BattleMode.First(mode)?first.moves:BattleMode.Last(mode)?last.moves:Math.Max(first.moves,last.moves);}
		public bool Both(int h){return valid && (BattleMode.Last(mode) || first.lethal) && (BattleMode.First(mode) || last.lethal) && Deadline()<=h;}
		public bool WonBoth(){return valid && (BattleMode.Last(mode)||first.won)&&(BattleMode.First(mode)||last.won);}
		public int Floor(int h){return BattleMode.First(mode)?first.Damage(h):BattleMode.Last(mode)?last.Damage(h):Math.Min(first.Damage(h),last.Damage(h));}
		public bool Random(){return (!BattleMode.Last(mode) && first.random) || (!BattleMode.First(mode) && last.random);}
		public static Plan Read(Obj reply,Items board){
			var a=new Plan();a.cards=board;
			var runs=Json.GetArray(reply,"runs");
			if(runs!=null)for(int i=0;i<runs.Count;i++){
				Obj r=(Obj)runs[i];
				if(Json.GetBool(r,"meFirst",false))a.first=Hit.Read(r);
				else a.last=Hit.Read(r);
			}
			if(a.first==null || a.last==null)throw new Exception("缺少先后手对照");
			return a;
		}
	}
}
