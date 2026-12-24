// Combined with the original Motion.Sig, Load and Dot by rates.py.
 class Ref {public int last; public double[] n,t;}
 static void Main(){
  var frames=new SortedDictionary<int,List<Tuple<int,double[],double[]>>>();
  foreach(var file in Directory.GetFiles(".","ov-*.png")){
   int i=int.Parse(Path.GetFileNameWithoutExtension(file).Substring(3));
   var rows=frames[i]=new List<Tuple<int,double[],double[]>>();
   using(var b=new Bitmap(file))Load(b);
   for(int r=1;r<=18;r++){
    Y=109+(r-1)*24;
    var n=Sig(129,100,126);var t=Sig(241,50,238);
    if(n!=null && t!=null)rows.Add(Tuple.Create(r,n,t));
   }
  }
  using(var w=new StreamWriter("rate-links.csv")){
   w.WriteLine("period,phase,ttl,slot,row,id");
   foreach(int period in new[]{1,5,10,25,50})
    for(int phase=0;phase<(period==50?5:period);phase++)
     foreach(int ttl in new[]{5,5*(period==50?3:period)}.Distinct()){
      var refs=new List<Ref>();
      foreach(var frame in frames){
       int i=frame.Key,m=(i-phase+300)%period;
       if(period==50 ? (m%5!=0 && m%5!=2) : m!=0)continue;
       foreach(var row in frame.Value){
        Ref best=null;double hi=0,second=0;
        foreach(var q in refs){
         if(q.last==i||i-q.last>ttl)continue;
         double s=Math.Min(Dot(q.n,row.Item2),Dot(q.t,row.Item3));
         if(s>hi){second=hi;hi=s;best=q;}else second=Math.Max(second,s);
        }
        if(hi<=.84||hi-second<=.08){
         best=new Ref{n=row.Item2,t=row.Item3};refs.Add(best);
        }
        best.last=i;
        w.WriteLine("{0},{1},{2},{3},{4},{5}",period,phase,ttl,i,row.Item1,refs.IndexOf(best)+1);
       }
      }
     }
  }
 }
}}
