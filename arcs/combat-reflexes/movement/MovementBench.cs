using System;
using System.IO;
using Map=System.Collections.Generic.Dictionary<string,object>;
namespace EveOS
{
    static class MovementBench
    {
        static int Main(string[] args)
        {
            if(args.Length==1 && args[0]=="--test"){MovementTests.Run();return 0;}
            if(args.Length!=0)return 2;
            var engine=new CombatReflex();
            string line;
            while((line=Console.ReadLine())!=null){
                try {
                    var request=Json.Parse(line).AsMap();
                    Console.WriteLine(Json.Encode(engine.Handle(request)));
                }
                catch(Exception ex){
                    Console.Error.WriteLine("Invalid replay: "+ex.GetType().Name);
                    return 1;
                }
            }
            return 0;
        }
    }
}
