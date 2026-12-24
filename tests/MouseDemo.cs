using EveOS;

// A separate entry point for testing the mouse MCP contract over stdio.
// Even the unused Windows backend is built without SendInput or SetCursorPos.
#if !CAPTURE_ONLY
#error Compile MouseDemo with CAPTURE_ONLY.
#endif
static class MouseDemo
{
    static int Main(string[] args)
    {
        if (args.Length<1 || args[0]!="--simulate") return 2;
        bool debug=false,combat=false,focus=false,moveAway=false;
        string board=null;
        for (int i=1;i<args.Length;i++)
        {
            if (args[i]=="--debug" && !debug) debug=true;
            else if (args[i].StartsWith("--board=") && board==null) board=args[i].Substring(8);
            else if (args[i]=="--move-away" && !moveAway) moveAway=true;
            else if (args[i]=="--focus" && !focus) focus=true;
            else if (args[i]=="--combat" && !combat) combat=true;
#if DSCAN
            else if (args[i]=="--lose-focus-after-two") DScanFixture.LoseFocusAfterTwo=true;
#endif
            else return 2;
        }
        var bindings=new KeyBindings(new[]{"Alt+C"},new[]{"Ctrl"},combat?new CombatProfile():null);
        using(var panel=board==null?null:new System.Drawing.Bitmap(board))
        {
            var session=new Session("mouse",new Demo{TestBoard=panel},true,bindings,focus);
            session.AutoMoveAway=moveAway;
            new Server("mouse",session,debug).Run();
        }
        return 0;
    }
}
