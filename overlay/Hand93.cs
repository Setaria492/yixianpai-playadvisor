using System;
using System.Collections.Generic;
using Obj=System.Collections.Generic.Dictionary<string,object>;
using Items=System.Collections.Generic.List<object>;
namespace DamageProbe {
 public static class Hand93 {
    // Public 1.0.3: Estimate builds a proxy only from the recent public used
    // cards of the opponent and public upgrade ids.
    // Only complete, same-name rank triples in the bundled battle_config are eligible.
    static bool UpgradeBase(int id){
        switch(id){
            case 0: case 2: case 3: case 5: case 6: case 7: case 8: 
            case 9: case 10: case 11: case 12: case 13: case 14: case 15: 
            case 16: case 17: case 18: case 20: case 21: case 22: case 23: 
            case 24: case 26: case 28: case 29: case 30: case 32: case 33: 
            case 34: case 35: case 36: case 37: case 38: case 39: case 40: 
            case 41: case 42: case 43: case 44: case 45: case 47: case 48: 
            case 49: case 50: case 51: case 52: case 53: case 54: case 55: 
            case 56: case 57: case 58: case 60: case 61: case 62: case 63: 
            case 64: case 65: case 66: case 67: case 68: case 69: case 70: 
            case 71: case 72: case 73: case 74: case 75: case 76: case 77: 
            case 78: case 79: case 80: case 81: case 82: case 83: case 84: 
            case 85: case 86: case 87: case 88: case 89: case 90: case 91: 
            case 92: case 93: case 94: case 95: case 96: case 97: case 98: 
            case 99: case 100: case 101: case 102: case 103: case 104: case 105: 
            case 106: case 107: case 108: case 109: case 110: case 111: case 112: 
            case 113: case 114: case 122: case 123: case 124: case 125: case 126: 
            case 127: case 128: case 129: case 130: case 131: case 132: case 133: 
            case 134: case 135: case 136: case 137: case 138: case 139: case 140: 
            case 141: case 142: case 143: case 144: case 151: case 152: case 153: 
            case 154: case 156: case 157: case 158: case 159: case 160: case 161: 
            case 162: case 163: case 164: case 165: case 166: case 183: case 184: 
            case 185: case 186: case 187: case 188: case 189: case 190: case 191: 
            case 192: case 193: case 194: case 195: case 196: case 197: case 198: 
            case 199: case 200: case 201: case 202: case 203: case 204: case 205: 
            case 206: case 207: case 208: case 209: case 210: case 213: case 214: 
            case 215: case 218: case 219: case 220: case 221: case 222: case 258: 
            case 260: case 261: case 262: case 263: case 264: case 265: case 266: 
            case 268: case 269: case 270: case 271: case 272: case 273: case 274: 
            case 275: case 277: case 278: case 286: case 288: case 289: case 291: 
            case 292: case 293: case 294: case 295: case 296: case 297: case 298: 
            case 300: case 301: case 302: case 303: case 306: case 307: case 308: 
            case 309: case 310: case 311: case 312: case 315: case 316: case 317: 
            case 318: case 319: case 320: case 323: case 324: case 325: case 330: 
            case 331: case 332: case 336: case 337: case 338: case 339: case 352: 
            case 353: case 354: case 355: case 356: case 357: case 358: case 359: 
            case 360: case 361: case 362: case 364: case 365: case 367: case 368: 
            case 371: case 372: case 373: case 374: case 375: case 376: case 377: 
            case 381: case 382: case 383: case 388: case 389: case 390: case 391: 
            case 392: case 393: case 394: case 395: case 397: case 398: case 400: 
            case 401: case 402: case 403: case 405: case 407: case 409: case 413: 
            case 415: case 416: case 417: case 418: case 419: case 420: case 422: 
            case 423: case 424: case 425: case 426: case 428: case 429: case 430: 
            case 431: case 432: case 433: case 434: case 435: case 436: case 437: 
            case 438: case 439: case 440: case 441: case 446: case 447: case 448: 
            case 455: case 456: case 457: case 458: case 459: case 460: case 461: 
            case 462: case 463: case 464: case 465: case 466: case 467: case 468: 
            case 469: case 470: case 472: case 473: case 474: case 475: case 476: 
            case 477: case 478: case 479: case 480: case 482: case 483: case 484: 
            case 485: case 486: case 487: case 488: case 1000001: case 1000002: case 1000003: 
            case 1000004: case 1000005: case 1000006: case 1000007: case 1000008: case 1000009: case 1000010: 
            case 1000011: case 1000012: case 1000013: case 1000014: case 1000015: case 1000016: case 1000017: 
            case 1000018: case 1000019: case 1000020: case 1000021: case 1000022: case 1000023: case 1000024: 
            case 1000025: case 1000026: case 1000027: case 1000028: case 1000029: case 1000030: case 1000031: 
            case 1000032: case 1000033: case 1000034: case 1000035: case 1000036: case 1000037: case 1000038: 
            case 1000039: case 1000040: case 1000041: case 1000042: case 1000043: case 1000044: case 1000045: 
            case 1000046: case 1000047: case 1000048: case 1000049: case 1000050: case 1000051: case 1000052: 
            case 1000053: case 1000054: case 1000055: case 1000056: case 1000057: case 1000058: case 1000059: 
            case 1000060: case 1000061: case 1000062: case 1000063: case 1000064: case 1000065: case 1000066: 
            case 1000088: case 1000089: case 1000090: case 1000091: case 1000092: case 1000093: case 1000094: 
            case 1000095: case 1000096: case 1000097: case 1000098: case 1000099: case 1000100: case 1000101: 
            case 1000102: case 1000103: case 1000104: case 1000105: case 1000106: case 1000107: case 1000108: 
            case 1000117: case 1000118: case 2000001: case 2000002: case 2000003: case 2000004: case 2000005: 
            case 2000006: case 2000007: case 2000008: case 2000009: case 2000010: case 2000011: case 2000012: 
            case 2000013: case 2000014: case 2000015: case 3000001: case 3000002: case 3000003: case 3000004: 
            case 3000005: case 3000006: case 3000007: case 3000008: case 3000009: case 3000010: case 3000011: 
            case 3000012: case 3000013: case 3000014: case 3000015: case 4000001: case 4000002: case 4000003: 
            case 4000004: case 4000005: case 4000006: case 4000008: case 4000009: case 4000010: case 4000011: 
            case 4000013: case 4000014: case 4000015: case 4000016: case 4000017: case 4000018: case 4000019: 
            case 4000020: case 4000021: case 4000022: case 4000023: case 4000024: case 4000025: case 4000026: 
            case 4000027: case 4000028: case 4000029: case 4000030: case 4000031: case 4000032: case 4000033: 
            case 4000034: case 4000035: case 4000036: case 4000037: case 4000038: case 4000039: case 4000040: 
            case 4000041: case 4000042: case 4000043: case 4000044: case 4000045: case 4000046: case 4000047: 
            case 4000048: case 4000049: case 4000050: case 4000051: case 4000052: case 4000053: case 4000054: 
            case 4000055: case 4000056: case 4000057: case 4000058: case 4000059: case 4000060: case 4000061: 
            case 4000062: case 4000063: case 4000064: case 4000065: case 4000066: case 4000067: case 4000068: 
            case 4000090: case 4000091: case 4000092: case 4000093: case 4000094: case 4000095: case 4000096: 
            case 4000097: case 4000098: case 4000099: case 4000100: case 4000101: case 4000102: case 4000103: 
            case 4000104: case 4000105: case 4000106: case 4000107: case 4000108: case 4000109: case 4000118: 
            case 4000119: case 5000001: case 5000002: case 5000003: case 5000004: case 5000005: case 5000006: 
            case 5000007: case 5000008: case 5000009: case 5000010: case 5000011: case 5000012: case 5000013: 
            case 5000014: case 5000015: case 6000001: case 6000003: case 6000004: case 6000005: case 6000006: 
            case 6000007: case 6000008: case 6000011: case 6000012: case 6000013: case 6000014: case 7000001: 
            case 7000002: case 7000003: case 7000004: case 7000006: case 7000007: case 7000008: case 7000009: 
            case 7000010: case 7000011: case 7000012: case 7000013: case 7000014: case 7000015: case 7000016: 
            case 7000017: case 7000018: case 7000019: case 7000020: case 7000021: case 7000022: case 7000023: 
            case 7000024: case 7000025: case 7000026: case 7000027: case 7000028: case 7000029: case 7000030: 
            case 7000031: case 7000032: case 7000033: case 7000034: case 7000035: case 7000036: case 7000037: 
            case 7000038: case 7000039: case 7000040: case 7000041: case 7000042: case 7000043: case 7000044: 
            case 7000045: case 7000046: case 7000047: case 7000048: case 7000049: case 7000050: case 7000051: 
            case 7000052: case 7000053: case 7000054: case 7000055: case 7000056: case 7000057: case 7000058: 
            case 7000059: case 7000060: case 7000061: case 7000062: case 7000063: case 7000064: case 7000065: 
            case 7000066: case 7000067: case 7000068: case 7000069: case 7000070: case 7000071: case 7000072: 
            case 7000073: case 7000094: case 7000095: case 7000096: case 7000097: case 7000098: case 7000099: 
            case 7000100: case 7000101: case 7000104: case 7000105: case 7000106: case 7000107: case 7000108: 
            case 7000110: case 7000111: case 7000112: case 7000113: case 7000114: case 7000115: case 7000116: 
            case 7000117: case 7000126: case 8000001: case 8000002: case 8000003: case 8000004: case 8000005: 
            case 8000006: case 8000007: case 8000008: case 8000009: case 8000010: case 8000011: case 8000012: 
            case 8000013: case 8000014: case 8000016: case 9000001: case 9000002: case 9000003: case 9000004: 
            case 9000005: case 9000006: case 9000007: case 9000008: case 9000009: case 9000010: case 9000011: 
            case 9000012: case 9000013: case 9000014: case 9000015: case 9000016: case 9000017: case 9000018: 
            case 9000019: case 9000020: case 9000021: case 9000022: case 9000023: case 9000024: case 9000025: 
            case 9000026: case 9000027: case 10000001: case 10000002: case 10000003: case 10000004: case 10000005: 
            case 10000006: case 10000007: case 10000008: case 10000009: case 10000010: case 10000011: case 10000012: 
            case 10000013: case 10000014: case 10000015: case 10000016: case 10000017: case 10000018: case 10000019: 
            case 10000020: case 10000021: case 10000022: case 10000023: case 10000024: case 10000025: case 10000026: 
            case 10000027: case 10000028: case 10000029: case 10000030: case 10000031: case 10000032: case 10000033: 
            case 10000034: case 10000035: case 10000036: case 10000037: case 10000038: case 10000039: case 10000040: 
            case 10000041: case 10000042: case 10000043: case 10000044: case 10000045: case 10000046: case 10000047: 
            case 10000048: case 10000050: case 10000051: case 10000052: case 10000053: case 10000054: case 10000055: 
            case 10000056: case 10000057: case 10000058: case 10000060: case 10000061: case 10000062: case 10000064: 
            case 10000065: case 10000066: case 10000067: case 10000068: case 10000090: case 10000091: case 10000092: 
            case 10000093: case 10000094: case 10000095: case 10000096: case 10000097: case 10000098: case 10000099: 
            case 10000100: case 10000101: case 10000102: case 10000103: case 10000104: case 10000105: case 10000106: 
            case 10000107: case 10000108: case 10000109: case 10000110: case 10000119: case 11000001: case 11000003: 
            case 11000004: case 11000005: case 11000007: case 11000008: case 11000009: case 11000011: case 11000012: 
            case 11000013: case 11000014: case 11000018: case 11000019: case 11000020: case 11000021: case 11000022: 
            case 11000023: case 11000024: case 11000025: case 11000026: case 99000100: case 99000101: case 99000102: 
            case 99000103: case 99000104: case 99000105: case 99000106: case 99000107: case 99000108: case 99000109: 
            case 99000110: case 99000111: case 99000112: case 99000113: case 99000114: case 99000200: case 99000201: 
            case 99000202: case 99000203: case 99000204: case 99000205: case 99000206: case 99000207: case 99000208: 
            case 99000209: case 99000210: case 99000211: case 99000212: case 99000213: case 99000214: case 99000215: 
            case 99000216: 
            return true;
            default:return false;
        }
    }
    static int Count(Items cards,int id){
        int n=0;foreach(object v in cards)if(Convert.ToInt32(v)==id)n++;return n;
    }
    // Consume only older evidence. Identical cards still visible together are protected.
    static int Consume(Items pool,List<int> stamps,Items shown,int id,int limit){
        int count=Math.Min(limit,Count(pool,id)-Count(shown,id));
        for(int k=0;k<count;k++){
            int index=pool.Count-1;
            while(index>=0 && Convert.ToInt32(pool[index])!=id)index--;
            if(index<0)return k;
            pool.RemoveAt(index);stamps.RemoveAt(index);
        }
        return Math.Max(0,count);
    }
    public static void Estimate(Items rows,int window){
        if(rows==null)return;
        var exact=new Dictionary<int,Items>();
        var publicCards=new Dictionary<int,Items>();
        foreach(Obj row in rows){
            int n=Convert.ToInt32(row["round"]);
            object src,raw;
            if(row.TryGetValue("source",out src) && (string)src=="exact" && row.TryGetValue("handCards",out raw) && raw is Items && ((Items)raw).Count>0)
                exact[n]=new Items((Items)raw);
            Items board;
            if(!publicCards.TryGetValue(n,out board))publicCards[n]=board=new Items();
            if(row.TryGetValue("cards",out raw) && raw is Items){
                Items observed=new Items();
                foreach(object x in (Items)raw){
                    int id=Convert.ToInt32(x);if(id<=0)continue;
                    observed.Add(id);
                    if(Count(observed,id)>Count(board,id))board.Add(id);
                }
            }
        }
        foreach(Obj row in rows){
            int n=Convert.ToInt32(row["round"]);
            int anchor=0;
            foreach(int r in exact.Keys)if(r<=n && r>anchor)anchor=r;
            row.Remove("handCards");row.Remove("lastExactRound");row.Remove("handWeights");
            row["source"]="unknown";
            var possible=new Items();
            var weights=new Obj();
            var stamps=new List<int>();
            if(anchor>0){
                row["lastExactRound"]=anchor;
                foreach(object x in exact[anchor]){possible.Add(Convert.ToInt32(x));stamps.Add(anchor);}
            }
            // Replay upgrades since the last duel, even outside the public window,
            // so spent exact copies cannot reappear when an upgrade ages out.
            int start=anchor>0?anchor+1:Math.Max(1,n-window+1);
            for(int r=start;r<=n;r++){
                for(int k=possible.Count-1;k>=0;k--)
                    if(stamps[k]!=anchor && stamps[k]<=r-window){possible.RemoveAt(k);stamps.RemoveAt(k);}
                Items cards;
                if(!publicCards.TryGetValue(r,out cards))continue;
                var seen=new Items();
                foreach(object x in cards){
                    int id=Convert.ToInt32(x);seen.Add(id);
                    if(Count(seen,id)<=Count(possible,id))continue;
                    if(UpgradeBase(id-10000))Consume(possible,stamps,cards,id-10000,2);
                    else if(UpgradeBase(id-20000)){
                        int used=Consume(possible,stamps,cards,id-10000,2);
                        Consume(possible,stamps,cards,id-20000,2*(2-used));
                    }
                }
                seen.Clear();
                foreach(object x in cards){
                    int id=Convert.ToInt32(x);seen.Add(id);
                    int need=Count(seen,id),at=-1;
                    for(int k=0;k<possible.Count;k++)if((int)possible[k]==id && --need==0){at=k;break;}
                    if(at<0){possible.Add(id);stamps.Add(r);}
                    else if(stamps[at]!=anchor)stamps[at]=r;
                }
            }
            for(int k=0;k<possible.Count;k++){
                string key=Convert.ToString(possible[k]);
                int last=stamps[k];
                if(last==anchor)for(int r=n;r>anchor;r--){
                    Items board;if(publicCards.TryGetValue(r,out board)&&board.Contains(possible[k])){last=r;break;}
                }
                double w=Math.Round(Math.Pow(.8,n-last),8);
                if(!weights.ContainsKey(key) || w>(double)weights[key])weights[key]=w;
            }
            if(possible.Count>0){
                row["handCards"]=possible;row["handWeights"]=weights;
                row["source"]=anchor==n?"exact":"proxy";
            }
        }
    }
    public static bool Include(int card,int sample,double weight){
        // Rotate uncertain holdings across counter searches, deterministically.
        return weight>=1 || ((card*.414213562373095+sample*.618033988749895)%1)<weight;
    }
 }
}
