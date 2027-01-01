using System; using System.IO; using System.Linq; using System.Collections.Generic; using LastShift;
int bad=0; void Is(string n, object a, object b){ var ok=Equals(a,b); if(!ok) bad++; Console.WriteLine($"{(ok?"ok  ":"FAIL")} {n}: {a}{(ok?"":" expected "+b)}"); }
var s=new Score();
Is("scav", s.Kill(Foe.Scav,false,10,0), "+100  Scav");
Is("pmc head 45m", s.Kill(Foe.Pmc,true,45,100), "+350  PMC, headshot, 45 m");
Is("streak 2", s.Kill(Foe.Scav,false,5,103), "+150  Scav, 2 in a row");
Is("streak ends", s.Kill(Foe.Raider,false,5,110), "+250  Raider");
Is("boss", s.Kill(Foe.Boss,true,5,200), "+2250  BOSS KILL, headshot");
Is("points", s.Points, 3100);
for(int i=0;i<500;i++) s.Fight(1);
Is("time capped", s.Points, 3100+240);
var w=s.WaveCleared(3,true); Is("wave", s.Points, 3340+750+500);
s.Factor*=1.5; s.Kill(Foe.Scav,false,5,500); Is("overtime", s.Points, 4590+150);
var r=s.Finish(true,DateTime.Now); Is("survived", r.Points, (int)(4740*1.25)); Is("counts",(r.Kills,r.Headshots,r.Bosses,r.Waves,r.Seconds),(6,2,1,3,500));
var p=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".json"); var b=new ScoreBoard(p);
Is("empty board", b.Load().Count,0);
for(int i=1;i<=12;i++) b.Add(r with {Points=i*100, When=DateTime.Now.AddSeconds(i)});
Is("ten kept", b.Load().Count,10); Is("best first", b.Load()[0].Points,1200); Is("too low", b.Add(r with {Points=50}),0); Is("second", b.Add(r with {Points=1150}),2); File.Delete(p);
var calm=new Moment(1,30,1,99,0,false,1,false,60,5,20,0,.5f);
float F(Perk k, Moment m)=>MathF.Round(PerkRules.ShotFactor(new HashSet<Perk>{k},m),3);
Is("nothing", PerkRules.ShotFactor(new HashSet<Perk>(),calm),1f);
foreach(var (k,m,on,off) in new (Perk,Moment,float,float)[]{
 (Perk.Berserker,calm with{Health=.25f},1.75f,1),(Perk.Untouched,calm,1.4f,1.4f),(Perk.LastRounds,calm with{Rounds=3},2,1),(Perk.FirstStrike,calm with{SinceLastShot=3},2.5f,1),
 (Perk.Adrenaline,calm with{SinceKill=2,Streak=9},1.75f,1),(Perk.LowProfile,calm with{Crouched=true},1.35f,1),(Perk.Rooted,calm with{Speed=0},1.3f,1),(Perk.RunAndGun,calm with{Speed=3},1.45f,1),
 (Perk.LuckyShot,calm with{Roll=.05f},4,1),(Perk.Precision,calm with{SemiAuto=true},1.5f,1),(Perk.HotStart,calm with{WaveAge=5},2,1),(Perk.ClosingTime,calm with{EnemiesLeft=2},2,1),
 (Perk.CloseQuarters,calm with{Nearest=5},1.6f,1),(Perk.Marksman,calm with{Nearest=40},1.7f,1),(Perk.Snowball,calm with{WavesCleared=5},1.4f,1)}){ Is(k+" on",F(k,m),on); Is(k+" off",F(k,calm),off); }
Is("untouched when hurt",F(Perk.Untouched,calm with{Health=.5f}),1f);
Is("fresh run first shot (infinite)",F(Perk.FirstStrike,calm with{SinceLastShot=float.PositiveInfinity}),2.5f);
Is("unique names", GunList.All.Select(g=>g.Name).Distinct().Count(), GunList.All.Length);
Is("steps", string.Join(",",GunList.All.GroupBy(g=>g.Step).Select(g=>g.Count())), "15,16,19,18,22,27,24");
string P(string t)=>System.Text.RegularExpressions.Regex.Replace(t,"<[^>]+>","").Replace("\n"," | ");
Is("ammo",P(AmmoText.Describe("M855A1",49,44,1)),"M855A1 | 49 damage, 44 penetration | Good up to armor class 4");
Is("buckshot",P(AmmoText.Describe("Buck",37,1,8)),"Buck | 8 x 37 damage, 1 penetration | Weak against armor");
Is("best",P(AmmoText.Describe("X",70,70,1)),"X | 70 damage, 70 penetration | Good up to armor class 6");
string K(params string[] kinds)=>string.Join(",",HealOrder.Pick(kinds.Select((k,n)=>(Id:$"{n}",k)).ToDictionary(x=>x.Id,x=>x.k)).Select(x=>x??"-"));
Is("keys start",K(HealOrder.Ai2,HealOrder.Bandage,HealOrder.Tourniquet,HealOrder.Tourniquet),"0,2,1");
Is("keys car kit",K(HealOrder.CarKit,HealOrder.Tourniquet,HealOrder.Tourniquet),"0,1,2");
Is("keys calok",K(HealOrder.Ifak,HealOrder.Calok,HealOrder.Tourniquet),"0,1,2");
Is("keys splint",K(HealOrder.Ifak,HealOrder.Calok,HealOrder.Tourniquet,HealOrder.Splint),"0,1,3");
Is("keys grizzly",K(HealOrder.Grizzly,HealOrder.Calok,HealOrder.Calok,HealOrder.Propital),"0,1,3");
Is("keys calok gone",K(HealOrder.Ifak,HealOrder.Tourniquet,HealOrder.Splint),"0,1,2");
Is("keys one left",K(HealOrder.Tourniquet),"-,0,-");
Is("keys nothing",K(),"-,-,-");
var call=new RollCall(); call.Want("boss"); call.Want("scav"); call.Want("scav"); call.Want("scav");
call.See("a","scav"); call.See("b","scav"); call.See("a","scav");
Is("roll missing",string.Join(",",call.Missing()),"boss,scav");
call.See("c","boss"); Is("roll boss came",string.Join(",",call.Missing()),"scav");
call.See("d","scav"); call.See("e","scav"); Is("roll one too many",$"{call.Missing().Count} {call.Seen} {call.Expected}","0 5 4");
call.Clear(); call.Want("scav"); call.Want("scav"); call.See("x","scav"); call.StopWaiting(); Is("roll gave up",$"{call.Missing().Count} {call.Expected}","0 1");
var camp=new CampingRules(); void Stay(float seconds, float x=0, float y=0, float z=0){ for(float t=0;t<seconds-.01f;t+=.25f) camp.Tick(x,y,z,.25f); }
camp.Tick(0,0,0,.25f); Stay(24.5f); Is("camp quiet",(camp.Warns,camp.Stacks),(false,0));
Stay(1); Is("camp warns",(camp.Warns,camp.Stacks,camp.SecondsLeft),(true,0,10));
Stay(10); Is("camp first stack",(camp.Stacks,camp.DamagePerSecond),(1,2f));
Stay(10); Is("camp stacks up",camp.Stacks,3);
Stay(5,4); Is("camp 4 m aside keeps stacking",(camp.Stacks,camp.ToGo),(4,3f));
Stay(200); Is("camp most",camp.Stacks,CampingRules.MostStacks);
camp.Tick(0,0,6.9f,.25f); Is("camp not far enough",camp.Stacks,CampingRules.MostStacks);
camp.Tick(0,0,7.1f,.02f); Is("camp cleared at once",(camp.Warns,camp.Stacks),(false,0));
Stay(36,0,0,7.1f); Is("camp new spot counts too",camp.Stacks,1);
camp.Tick(0,3,7.1f,.02f); Is("camp other floor",camp.Stacks,0);
camp.Reset(); camp.Tick(50,0,0,.02f); for(int i=0;i<480;i++) camp.Tick(50+3*MathF.Sin(i*.25f),0,0,.25f); Is("camp strafing does not help",camp.Stacks,CampingRules.MostStacks);
camp.Reset(); var most=0; for(int i=0;i<480;i++){ camp.Tick(i*.25f*1.5f,0,0,.25f); most=Math.Max(most,camp.Stacks+(camp.Warns?1:0)); } Is("camp walking is fine",most,0);
camp.Reset(); Is("camp reset",(camp.Warns,camp.Stacks),(false,0));
foreach(var (n,x,y,z,on) in new[]{("yard spawn",10.5f,0f,-43.6f,true),("gate_o spawn",12.6f,1.2f,52.7f,true),("gate_o spawn 2",10.2f,1.1f,58.8f,true),("office upstairs",15.2f,4.6f,47.5f,false),("office ground",20f,1.1f,44f,false),
 ("main hall",8.1f,.1f,-8.6f,false),("hall by the yard door",16.7f,.1f,-35f,false),("yard lobby",16f,.1f,-39f,false),("lab corridor",30f,0f,-39.5f,false),("gate 13 hall",45f,.2f,-48f,false),("gate m tunnel",-19.3f,.3f,-38.5f,false),("office stairs",9f,2.8f,42.5f,false),("north west hall",2f,1.1f,63f,false)}) Is("closed: "+n,ClosedAreas.Contain(x,y,z),on);
string Kl(Cause c,string who=null,bool self=false,string gun=null,string ammo=null,string part=null,float m=0,float h=-1)=>P(KillerText.Describe(c,who,self,gun,ammo,part,m,h));
Is("killer shot",Kl(Cause.Shot,"Vasya (Scav)",false,"AKM","PS","head",23.4f,.42f),"KILLED BY | Vasya (Scav) | AKM, PS | Hit in the head  -  23 m away  -  had 42% health left");
Is("killer died too",Kl(Cause.Shot,"Killa",false,"RPK-16",null,"chest",5,0),"KILLED BY | Killa | RPK-16 | Hit in the chest  -  5 m away  -  died too");
Is("killer hammer",Kl(Cause.Melee,"Tagilla",false,"Dead Blow",null,"chest",1,1),"KILLED BY | Tagilla | Dead Blow | Hit in the chest  -  1 m away  -  had 100% health left");
Is("killer blast",Kl(Cause.Blast,"Bob (USEC)",false,"M4A1","M855","chest",12,1),"KILLED BY | Bob (USEC) | Explosion | 12 m away  -  had 100% health left");
Is("killer own grenade",Kl(Cause.Blast,"Me",true),"KILLED BY | YOURSELF | Your own explosion");
Is("killer camping",Kl(Cause.Camping,"Vasya (Scav)"),"KILLED BY | CAMPING | You stayed around the same spot for too long");
Is("killer bled",Kl(Cause.Bleeding,"Vasya (Scav)",false,"AKM","PS","head",40,1),"KILLED BY | Vasya (Scav) | You bled out after their hit | 40 m away  -  had 100% health left");
Is("killer nobody",Kl(Cause.Bleeding),"KILLED BY | BLOOD LOSS"); Is("killer unknown",Kl(Cause.Unknown),"KILLED BY | SOMETHING UNKNOWN");
string Wv(int n,int l=0,bool o=false,bool h=false)=>string.Join(" ",WavePlan.Build(n,"pmcBEAR",l,o,h).Select(x=>x.Role+x.Count));
Is("wave 1",Wv(1),"cursedAssault3"); Is("wave 5",Wv(5),"bossTagilla1 cursedAssault3"); Is("wave 10",Wv(10),"bossKilla1 bossTagilla1 cursedAssault4"); Is("wave 11",Wv(11),"pmcBot9"); Is("wave 12",Wv(12),"pmcBEAR10"); Is("wave 15",Wv(15),"bossKilla1 bossTagilla1 cursedAssault9"); Is("wave 40",Wv(40),"bossKilla1 bossTagilla1 cursedAssault10"); Is("overtime",Wv(4,0,true),"pmcBEAR5");
Is("level 1 same waves",Wv(4,1),Wv(4)); Is("level 2",Wv(1,2),"cursedAssault4"); Is("level 3 boss",Wv(5,3),"bossTagilla1 cursedAssault4 pmcBot2"); Is("level 3 normal",Wv(6,3),"pmcBEAR7"); Is("level 8 final",Wv(10,8),"bossKilla1 bossKilla1 bossTagilla1 cursedAssault5 pmcBot2"); Is("level 8 wave 5",Wv(5,8),"bossKilla1 bossTagilla1 cursedAssault4 pmcBot2"); Is("hunted",Wv(1,0,false,true),"bossTagilla1 cursedAssault3"); Is("hunted boss wave",Wv(5,0,false,true),Wv(5));
Is("8 rules",Enum.GetValues<Rule>().Length,Levels.Highest); Is("rule texts differ",Enum.GetValues<Rule>().Select(Levels.Text).Distinct().Count(),8); Is("level 8 text",Levels.Describe(8).Split('\n').Length,9); Is("factor",Levels.Factor(3).ToString("0.0",System.Globalization.CultureInfo.InvariantCulture),"1.3");
var root=args[0]; var cardCode=File.ReadAllText(Path.Combine(root,"Client","Cards.cs")); var readme=File.ReadAllText(Path.Combine(root,"README.md"));
foreach(var g in Goals.All){ Is("reward exists "+g.Reward, g.IsGun?GunList.All.Count(x=>x.Name==g.Reward):cardCode.Split("\""+g.Reward+"\"").Length-1,1); Is("in readme "+g.Id, readme.Contains($"| {g.Text} | {g.RewardText} |"),true); }
foreach(var x in Enum.GetValues<Rule>()) Is("readme level "+(int)x, readme.Contains($"| {(int)x} | {Levels.Text(x)} |"),true);
Is("goal ids differ",Goals.All.Select(g=>g.Id).Distinct().Count(),10);
string Got(Progress q,Facts f)=>string.Join(",",q.Check(f).Select(g=>g.Id));
var pr=new Progress(); Is("nothing yet",Got(pr,new Facts()),""); Is("locked",(pr.IsLocked("Reaper"),pr.IsLocked("Vampire")),(true,false)); Is("no guns yet",pr.OpenGuns().Count,0);
Is("wave 3",Got(pr,new Facts(Waves:3)),"wave3"); Is("only once",Got(pr,new Facts(Waves:4)),""); Is("gun open",string.Join(",",pr.OpenGuns()),"Mossberg 590A1");
Is("9 headshots",Got(pr,new Facts(Headshots:9)),""); Is("10 headshots",Got(pr,new Facts(Headshots:10)),"heads"); Is("open now",pr.IsLocked("Reaper"),false);
Is("streak",Got(pr,new Facts(BestStreak:4)),"streak"); Is("pistol boss",Got(pr,new Facts(Bosses:1,PistolBoss:true)),"boss,pistol"); Is("kills",Got(pr,new Facts(TotalKills:100)),"kills"); Is("clean",Got(pr,new Facts(CleanWaves:3)),"clean"); Is("far",Got(pr,new Facts(LongShots:3)),"far");
Is("win",Got(pr,new Facts(WonLevel:0)),"win"); Is("level 2 is not 3",Got(pr,new Facts(WonLevel:2)),""); Is("win 3",Got(pr,new Facts(WonLevel:3)),"win3"); Is("all done text",pr.Describe(4),"<b>GOALS  10/10</b>");
var lv=new Progress(); Is("first win opens 1",(lv.Won(0),lv.Open),(true,1)); Is("again opens nothing",(lv.Won(0),lv.Open),(false,1)); for(int i=1;i<8;i++) lv.Won(i); Is("all levels",lv.Open,8); Is("no level 9",(lv.Won(8),lv.Open,lv.Wins),(false,8,10));
var pf=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".json"); Is("no file",Progress.Load(pf),null); lv.Level=5; lv.Kills=77; lv.Done.Add("win"); lv.Save(pf); var bk=Progress.Load(pf); Is("saved and read",(bk.Open,bk.Level,bk.Kills,bk.Wins,string.Join(",",bk.Done)),(8,5,77,10,"win"));
File.WriteAllText(pf,"{\"Open\":2,\"Level\":99,\"Done\":null}"); bk=Progress.Load(pf); Is("odd file",(bk.Open,bk.Level,bk.Done.Count),(2,2,0)); File.WriteAllText(pf,"{oops"); Is("broken file",(Progress.Load(pf),File.Exists(pf),File.Exists(pf+".broken")),((Progress)null,false,true)); File.Delete(pf+".broken");
var sc=new Score(); for(int i=0;i<4;i++) sc.Kill(Foe.Scav,false,i==0?45:5,i*5); sc.Kill(Foe.Scav,false,5,100); sc.WaveCleared(1,true); sc.WaveCleared(2,false); Is("score facts",(sc.BestStreak,sc.LongShots,sc.CleanWaves),(4,1,1)); Is("level kept",sc.Finish(false,DateTime.Now,3).Level,3);
File.WriteAllText(pf,"[{\"Points\":29481,\"Waves\":9,\"Kills\":50,\"Headshots\":28,\"Bosses\":2,\"Seconds\":753,\"Survived\":false,\"When\":\"2026-12-31T14:58:12+02:00\"}]"); var old=new ScoreBoard(pf); Is("old scores still read",(old.Load()[0].Points,old.Load()[0].Level),(29481,0)); File.Delete(pf);
{
  // Runs the hand-over four times a second, as the game does, and tells when what happened.
  string Play(Func<float,bool> reloading, float until){ var h=new HandOver(); h.Start(0); var s=""; for(var t=0f;t<=until;t+=.25f){ var x=h.Next(t,reloading(t)); if(x!=HandOverStep.Wait) s+=$"{x}@{t} "; } return s.Trim(); }
  Is("no reload: asked at once, then harder", Play(t=>false,5), "Drop@0 Remove@2.25 Force@4.5");
  Is("reload of 6 s: nothing is touched before it ends", Play(t=>t<6,7), "Drop@6");
  Is("reload that starts after the question: asked again later", Play(t=>t>=1&&t<5,6), "Drop@0 Drop@5");
  Is("reload that never ends: only after the longest wait", Play(t=>true,20), "Drop@15 Remove@17.25 Force@19.5");
  Is("force is repeated", Play(t=>false,7), "Drop@0 Remove@2.25 Force@4.5 Force@6.75");
}
{
  // Asks as often as the game does. Tells how often each answer came and when the first of them was.
  string Look(Func<float,(float X,float Y)> at, Func<float,bool> busy, float until){ var r=new StuckRules(); var first=new SortedDictionary<StuckStep,(int N,float T)>(); for(var i=0;i*.4f<=until;i++){ var t=i*.4f; var p=at(t); var x=r.Next("a",p.X,p.Y,0,t,busy(t)); if(x!=StuckStep.Fine) first[x]=first.TryGetValue(x,out var f)?(f.N+1,f.T):(1,t); } return string.Join(" ",first.Select(f=>FormattableString.Invariant($"{f.Key}@{f.Value.T:0}"))); }
  Is("walking is fine", Look(t=>(t*2,0),t=>false,120), "");
  Is("slow walking is fine", Look(t=>(t*.2f,0),t=>false,120), "");
  Is("standing for 30 s", Look(t=>(0,0),t=>false,30.5f), "Move@30");
  Is("back and forth on the spot is standing", Look(t=>(t%2,0),t=>false,30.5f), "Move@30");
  Is("moved away in time", Look(t=>(t>29?10:0,0),t=>false,58), "");
  Is("moved by us, starts from zero", Look(t=>(t>30.2f?30:0,0),t=>false,59), "Move@30");
  Is("up the stairs is moving", Look(t=>(0,t>20?4:0),t=>false,49), "");
  Is("nothing during a fight", Look(t=>(0,0),t=>true,200), "");
  Is("still there after a long fight: moved first, not replaced", Look(t=>(0,0),t=>t<100,105), "Move@100");
  Is("cannot be moved", Look(t=>(0,0),t=>false,45), "Move@30 Replace@40");
  var two=new StuckRules(); two.Next("a",0,0,0,0,false); two.Next("b",0,0,0,20,false); Is("everyone has their own time", (two.Next("a",0,0,0,31,false),two.Next("b",0,0,0,31,false)), (StuckStep.Move,StuckStep.Fine));
}
{
  string W(int n,int players,int level=0)=>string.Join(",",WavePlan.ForTeam(WavePlan.Build(n,"pmc",level,false,false),players).Select(x=>$"{x.Role}{x.Count}"));
  foreach(var n in Enumerable.Range(1,30)) Is($"wave {n} alone is unchanged", W(n,1,8), string.Join(",",WavePlan.Build(n,"pmc",8,false,false).Select(x=>$"{x.Role}{x.Count}")));
  Is("wave 1 for two", W(1,2), "cursedAssault5"); Is("wave 1 for four", W(1,4), "cursedAssault8");
  Is("bosses do not multiply", W(10,3), "bossKilla1,bossTagilla1,cursedAssault8"); Is("late wave has a limit", W(16,5), "pmc20");

  T Trip<T>(byte[] sent, MessageKind want, Func<BinaryReader,T> read){ using var reader=TeamMessages.Open(sent,out var kind); Is($"{want} kind",kind,want); var got=read(reader); Is($"{want} is read to the end",reader.BaseStream.Position,reader.BaseStream.Length); return got; }
  var state=new TeamState(2,TeamPhase.Fighting,7,3,12.5f,9,true); Is("state", Trip(TeamMessages.Write(state),MessageKind.State,TeamMessages.ReadState), state);
  var status=new MemberStatus(2,-1,true,false,true); Is("status", Trip(TeamMessages.Write(status),MessageKind.Status,TeamMessages.ReadStatus), status);
  var dead=new List<DeathReport>{new(3,"a",true,1,2,3),new(4,null,false,0,0,0)}; var back=Trip(TeamMessages.Write(dead),MessageKind.Deaths,TeamMessages.ReadDeaths); Is("deaths",(back.Count,back[0],back[1].Killer),(2,dead[0],""));
  var hurt=new HurtRequest("bot",35); Is("hurt", Trip(TeamMessages.Write(hurt),MessageKind.Hurt,TeamMessages.ReadHurt), hurt);
  var load=Trip(TeamMessages.Write(new LoadRequest(5,new List<(string,string)>{("x/y","r"),("z",null)})),MessageKind.Load,TeamMessages.ReadLoad); Is("load",(load.Number,load.Models.Count,load.Models[0],load.Models[1]),(5,2,("x/y","r"),("z","")));
  Is("loaded", Trip(TeamMessages.Write(new LoadAnswer("me",5)),MessageKind.Loaded,TeamMessages.ReadLoaded), new LoadAnswer("me",5));
  var add=Trip(TeamMessages.Write(new AddedItem("p","main",true,1,2,true,new byte[]{1,2,3})),MessageKind.Add,TeamMessages.ReadAdded); Is("added",(add.Parent,add.Container,add.InGrid,add.X,add.Y,add.Rotated,string.Join("",add.Item)),("p","main",true,1,2,true,"123"));
  var change=Trip(TeamMessages.Write(new ChangedItem("m",null,10,-1,-1)),MessageKind.Change,TeamMessages.ReadChanged); Is("changed without magazine",change,new ChangedItem("m",null,10,-1,-1));
  change=Trip(TeamMessages.Write(new ChangedItem("m",new byte[]{9},-1,-1,-1)),MessageKind.Change,TeamMessages.ReadChanged); Is("changed magazine",string.Join("",change.Magazine),"9");
  Is("gone", Trip(TeamMessages.Write(MessageKind.Gone,"id"),MessageKind.Gone,x=>x.ReadString()), "id");
  Is("other version is refused", TeamMessages.Open(new byte[]{99,1,0},out _), null); Is("nothing is refused", TeamMessages.Open(Array.Empty<byte>(),out _), null);
  bool Throws(byte[] sent, Action<BinaryReader> read){ try { using var reader=TeamMessages.Open(sent,out _); read(reader); return false; } catch(IOException){ return true; } catch(InvalidDataException){ return true; } }
  Is("cut short", Throws(TeamMessages.Write(add)[..^1],x=>TeamMessages.ReadAdded(x)), true);
  Is("silly count", Throws(new byte[]{TeamMessages.Version,(byte)MessageKind.Deaths,255,255,255,127},x=>TeamMessages.ReadDeaths(x)), true);

  var team=new TeamRules(); var both=new[]{"b","c"};
  Is("nobody heard of, nobody to wait for",(team.AllReady(both,1,0,0),team.Speakers(both,0)),(true,0));
  team.Heard("b",new(1,0,false,false,false),0); team.Heard("c",new(1,-1,false,true,false),0);
  Is("one is ready",(team.Ready(both,1,0,1),team.AllReady(both,1,0,1)),(1,false));
  Is("overtime counts for all",(team.Any(both,1,1,m=>m.Overtime),team.Any(both,1,1,m=>m.Hunted)),(true,false));
  Is("whoever goes silent is not waited for",team.AllReady(both,1,0,7),true);
  team.Heard("b",new(1,0,true,false,false),10); team.Heard("c",new(1,0,false,false,false),10);
  Is("one down",(team.IsDown("b"),team.IsDown("c"),team.AllDown(both,1,10)),(true,false,false));
  team.Heard("c",new(1,0,true,false,false),11); Is("all down",team.AllDown(both,1,11),true);
  Is("down in the last run does not count",team.AllDown(both,2,11),false); Is("ready in the last run does not count",team.AllReady(both,2,0,11),false);
  Is("whoever left is not asked",team.AllDown(new[]{"b"},1,11),true); team.Clear(); Is("cleared",team.IsDown("b"),false);

  var far=new Progress{Open=1}; Is("a teammate's level opens only the next one",(far.Won(6),far.Open),(true,2)); var own=new Progress{Open=2}; Is("own level opens the next",(own.Won(2),own.Open),(true,3)); Is("an old level opens nothing",(own.Won(1),own.Open),(false,3));
  string Plain(params OwnedPerk[] owned) => System.Text.RegularExpressions.Regex.Replace(PerkText.List(owned), "<[^>]*>", "").Replace("\n", "|");
  Is("no perks yet", Plain(), "YOUR PERKS||None yet. You can pick one after each wave.");
  Is("a perk and how far it is", Plain(new OwnedPerk("Reaper","More.",false,"12% now")), "YOUR PERKS||Reaper  12% now|More.");
  Is("the same one twice is one line", Plain(new OwnedPerk("Thick skin","Less.",false), new OwnedPerk("All in","Triple.",true), new OwnedPerk("Thick skin","Less.",false)), "YOUR PERKS||Thick skin  x2|Less.||All in|Triple.");
}
Console.WriteLine(bad==0?"ALL GOOD":bad+" FAILED");
