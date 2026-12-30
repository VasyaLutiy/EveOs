using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
#if DIRECT_PILOT
    // The first guard failure, and refusals that name a program in front of EVE or a
    // held modifier. After releases. Never persist arguments, images or operation IDs.
    static class GuardLog
    {
        internal static void Record(string sessionId,object failure)
        {
            try {
                string root=LogFiles.DirectoryPath;
                Directory.CreateDirectory(root);
                var utc=DateTime.UtcNow;
                var path=Path.Combine(root,"guard-"+utc.ToString("yyyyMMdd",CultureInfo.InvariantCulture)+".jsonl");
                File.AppendAllText(path,Json.Encode(new {utc=utc.ToString("o"),sessionId,failure})+"\n",new UTF8Encoding(false));
            } catch {
                try { Console.Error.WriteLine("EveOS: guard log unavailable."); } catch { }
            }
        }
    }
    // Signals to the pilot and the window of the pilot, #133. One line per step, also
    // without --debug. Never the token of the local server or its address.
    static class WakeLog
    {
        static readonly object gate=new object();
        // The tests keep their lines apart.
        internal static string Folder {get;set;}
        internal static void Write(string step,Map fields=null)
        {
            try {
                var utc=DateTime.UtcNow;
                var row=new Map{{"utc",utc.ToString("o",CultureInfo.InvariantCulture)},{"step",step},{"pid",Pid}};
                if(fields!=null)foreach(var f in fields)if(f.Value!=null)row[f.Key]=f.Value;
                string root=Folder??LogFiles.DirectoryPath,line=Json.Encode(row)+"\n";
                lock(gate){
                    Directory.CreateDirectory(root);
                    string path=Path.Combine(root,"wake-"+utc.ToString("yyyyMMdd",CultureInfo.InvariantCulture)+".jsonl");
                    // The host of the window writes here as well.
                    for(int attempt=0;;attempt++)try{File.AppendAllText(path,line,new UTF8Encoding(false));return;}
                        catch(IOException){if(attempt>=4)throw;Thread.Sleep(5);}
                }
            } catch {
                try { Console.Error.WriteLine("EveOS: wake log unavailable."); } catch { }
            }
        }
        static readonly int Pid=Process.GetCurrentProcess().Id;
    }
#endif
    // Called only by the diagnostics writer. Multiple local MCP servers share this file.
    static class ErrorLog
    {
        internal const string FileName="error.log";
        static readonly UTF8Encoding Utf8=new UTF8Encoding(false);
        static readonly string[] Fields={"utc","runId","callId","combatRun","backend","tool","stage","status",
            "reason","foreground","heldModifier","keyVariant","missingField","unexpectedField","detail","latestFrameId","latestSourceAgeMs","inputAttempts",
            "module","moduleSlot","moduleKey","desired","previous","moduleBeforeInput","moduleObserved","moduleResult",
            "moduleCheckMs","moduleCheckSamples","moduleCheckGaps","moduleCheckLastGap","moduleCheckResult",
            "moduleConfirmMs","moduleConfirmSamples","moduleConfirmGaps","moduleConfirmLastGap","moduleConfirmResult",
            "inputEvents","keyEvents","buttonEvents","releaseSucceeded","halted","delivery"};
        internal static void Append(string directory,Map source)
        {
            try {
                var row=new Map();
                foreach(string name in Fields)
                    if(source.Get(name)!=null)row.Add(name,source[name]);
                if(!row.ContainsKey("reason"))row["reason"]=Equals(row.Get("status"),"unconfirmed")?
                    "unconfirmed":"delivery_failed";
                string path=Path.Combine(directory,FileName);
                string line=Json.Encode(row)+"\n";
                // An append holds the exclusive writer handle for a single line.
                for(int attempt=0;;attempt++){
                    try { File.AppendAllText(path,line,Utf8);return; }
                    catch(IOException ex){
                        if((ex.HResult&65535)!=32 || attempt>=4)throw;
                        Thread.Sleep(5);
                    }
                }
            } catch {
                try { Console.Error.WriteLine("EveOS: error.log unavailable."); } catch { }
            }
        }
    }
    // The queue accepts only small, explicitly projected values. Neither requests
    // nor MCP replies (including screenshots) are retained by the writer.
    sealed class DebugLog : IDisposable
    {
        readonly BlockingCollection<object> queue;
        readonly Thread writer;
        readonly int normalLimit;
        readonly string directory;
        readonly bool errorsOnly;
        readonly long segmentBytes,closedBytes;
        readonly string runId=Guid.NewGuid().ToString("N");
        readonly string stem;
        readonly Map header;
        readonly UTF8Encoding utf8=new UTF8Encoding(false);
        readonly Action beforeWrite;
        int calls,failures,dropped,disposed,part;
        long sequence;
        FileStream file;
        volatile bool disabled;
        string stopReason="eof";
        internal int Dropped { get { return Volatile.Read(ref dropped); } }
        internal bool Disabled { get { return disabled; } }
        internal string RunId { get { return runId; } }

        internal static DebugLog Open(Session session,bool errorsOnly=false)
        {
            try { return new DebugLog(session,LogFiles.DirectoryPath,errorsOnly:errorsOnly); }
            catch { Warn(); return null; }
        }
        static void Warn()
        {
            try { Console.Error.WriteLine("EveOS: debug log unavailable. Diagnostics disabled."); }
            catch { }
        }

        internal DebugLog(Session session,string directory,long segmentBytes=10*1024*1024,
            long closedBytes=50*1024*1024,int capacity=1024,Action beforeWrite=null,bool errorsOnly=false)
        {
            this.directory=directory;
            this.errorsOnly=errorsOnly;
            this.segmentBytes=segmentBytes;
            this.closedBytes=closedBytes;
            this.beforeWrite=beforeWrite;
            queue=new BlockingCollection<object>(capacity);
            normalLimit=capacity-Math.Max(1,capacity/32);
            stem="eveos-"+DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmssfff'Z'",CultureInfo.InvariantCulture)+"-"+runId+"-";
            header=new Map {{"version",ServerVersion.Mouse},{"mode","mouse"},
                {"backend",session.MouseSimulation?"simulation":"win32"},{"speed",session.DefaultSpeed},{"combat",session.CombatEnabled},
                {"allowedKeys",session.PressEnabled?session.Bindings.Names:new string[0]},
                {"allowedClickModifiers",session.PressEnabled?session.Bindings.ClickModifiers:new string[0]}};
            writer=new Thread(WriteLoop){IsBackground=true,Name="EveOS diagnostics"};
            writer.Start();
        }

        internal CallTrace Begin(string name,Map args,long received)
        {
            if (disabled) return null;
            var c=new CallTrace(this,Interlocked.Increment(ref calls),received);
            var start=c.Start(name,args);
            if(!errorsOnly)Submit(start,false);
            return c;
        }
        internal void End(CallTrace call)
        {
            if(call.Failed)Interlocked.Increment(ref failures);
            if(!errorsOnly || call.Failed)Submit(call,call.Failed);
        }
        internal void CombatFailure(string tool,string run,string reason,int? inputEvents)
        {
            Submit(new Map{{"event","combat.failed"},{"utc",DateTime.UtcNow.ToString("o")},{"tool",tool},
                {"stage","combat"},{"status","stopped"},{"combatRun",run},
                {"reason",CallTrace.SafeReason(reason)??"combat_failed"},{"inputEvents",inputEvents}},true);
        }
        internal void UnsupportedMethod(string method)
        {
            // Optional MCP discovery methods are not failed tool calls.
            if (method!="resources/list" && method!="resources/templates/list" && method!="prompts/list" &&
                method!="logging/setLevel") method="unknown";
            Submit(new Map {{"event","rpc.unsupported"},{"method",method}},false);
        }
        void Submit(object record,bool critical)
        {
            if (disabled) return;
            try
            {
                if ((!critical && queue.Count>=normalLimit) || !queue.TryAdd(record))
                    Interlocked.Increment(ref dropped);
            }
            catch (InvalidOperationException) { Interlocked.Increment(ref dropped); }
        }
        internal void Stopping(string why)
        {
            if(why!="eof" && Interlocked.CompareExchange(ref stopReason,why,"eof")=="eof")
                Submit(new Map {{"event","run.halted"},{"reason",why},{"utc",DateTime.UtcNow.ToString("o")}},true);
        }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed,1)!=0) return;
            queue.CompleteAdding();
            if (writer.Join(2000)) queue.Dispose();
        }

        void WriteLoop()
        {
            try
            {
                Directory.CreateDirectory(directory);
                if(!errorsOnly){
                    Prune();
                    header["event"]="run.start";
                    Emit(header);
                    file.Flush();
                }
                var flush=Stopwatch.StartNew();
                foreach (object item in queue.GetConsumingEnumerable())
                {
                    var call=item as CallTrace;
                    if (beforeWrite!=null) beforeWrite();
                    if (call==null) Emit((Map)item);
                    else call.WriteTo(this);
                    // Some hosts terminate the child without closing stdin. Flush on
                    // draining each burst rather than buffering the final tool for 200 ms.
                    if (errorsOnly)continue;
                    if (queue.Count==0 || flush.ElapsedMilliseconds>=200 ||
                        (call!=null && (call.Reason!=null || (call.Delivery!="written" && call.Delivery!="local"))))
                    {
                        file.Flush();
                        flush.Restart();
                    }
                }
                if(errorsOnly)return;
                Emit(new Map {{"event","run.stop"},{"reason",stopReason},{"calls",calls},
                    {"failedCalls",failures},{"droppedBatches",Dropped}});
                file.Dispose();
                file=null;
                Prune();
            }
            catch { disabled=true; Warn(); }
            finally { if (file!=null) try { file.Dispose(); } catch { } }
        }
        internal void Emit(Map record,bool failure=false)
        {
            record["logger"]="EveOS";
            record["schema"]=1;
            record["runId"]=runId;
            record["seq"]=++sequence;
            if (Equals(record["event"],"call.finish"))
            {
                record["backend"]=header["backend"];
                record["version"]=header["version"];
            }
            if (!record.ContainsKey("utc")) record["utc"]=DateTime.UtcNow.ToString("o",CultureInfo.InvariantCulture);
            if(failure || Equals(record["event"],"combat.failed"))ErrorLog.Append(directory,record);
            if(errorsOnly)return;
            byte[] line=utf8.GetBytes(Json.Encode(record)+"\n");
            if (file==null || file.Position+line.Length>segmentBytes)
            {
                if (file!=null) { file.Dispose(); file=null; Prune(); }
                string path=Path.Combine(directory,stem+(++part).ToString("D6",CultureInfo.InvariantCulture)+".jsonl");
                file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read,65536);
            }
            file.Write(line,0,line.Length);
        }
        // Never traverse directories. Require an EveOS segment name, an exclusive
        // open and a matching run ID in its first record. Active writers are skipped.
        void Prune()
        {
            long kept=0;
            var oldest=DateTime.UtcNow.AddDays(-7);
            var files=new DirectoryInfo(directory).GetFiles("eveos-*.jsonl");
            foreach (var f in files.OrderByDescending(x=>x.LastWriteTimeUtc).ThenByDescending(x=>x.Name,StringComparer.Ordinal))
            {
                try
                {
                    var match=LogFiles.Segment.Match(f.Name);
                    if (!match.Success || (f.Attributes&FileAttributes.ReparsePoint)!=0) continue;
                    using (var stream=new FileStream(f.FullName,FileMode.Open,FileAccess.Read,FileShare.None))
                    {
                        byte[] prefix=new byte[4096];
                        int n=stream.Read(prefix,0,prefix.Length);
                        int end=Array.IndexOf(prefix,(byte)10,0,n);
                        if (end<0) continue;
                        string line=utf8.GetString(prefix,0,end);
                        // The writer appends these three fields together on every line.
                        if (!line.Contains("\"logger\":\"EveOS\",\"schema\":1,\"runId\":\""+match.Groups[1].Value+"\",\"seq\":")) continue;
                    }
                    if (f.LastWriteTimeUtc<oldest || kept+f.Length>closedBytes) f.Delete();
                    else kept+=f.Length;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    static class ServerVersion { internal const string Mouse="0.1.38"; }

    sealed class CallTrace
    {
        struct InputStamp
        {
            internal long At;
            internal string Kind;
            internal int Code;
            internal bool Success;
            internal int? Error;
        }
        readonly DebugLog log;
        readonly long received;
        readonly DateTime started;
        // A mouse call can send at most ten wheel ticks, four button events
        // or a bounded key chord. No per-pixel or operator activity is recorded.
        readonly InputStamp[] inputs=new InputStamp[128];
        int count,completed,moveAttempts,moves;
        int fromX,fromY,lastX,lastY;
        long moveStart,legStart,moveTicks,entered,failedAt,ended,captureStart,waitStart;
        string tool;
        bool finished;
        internal readonly int Id;
        internal readonly Map Fields=new Map();
        internal string Stage="dispatch", Status="observed", Reason, Delivery="not_written";
        internal bool ReleaseFailed,Halted;
        internal bool Failed { get { return Reason!=null || Status=="rejected" || Status=="unconfirmed" ||
            ReleaseFailed || (Delivery!="written" && Delivery!="local"); } }
        internal string Detail;
        internal int? NativeError;
        struct Difference { internal int X,Y,W,H; internal uint Dpi; }
        Difference expected,actual;
        internal void Position(int x,int y,int ax,int ay)
        {
            Detail="cursor_changed";
            expected.X=x; expected.Y=y; actual.X=ax; actual.Y=ay;
        }
        internal void DpiChange(uint oldDpi,uint newDpi)
        {
            Detail="dpi_changed";
            expected.Dpi=oldDpi; actual.Dpi=newDpi;
        }
        internal void GeometryChange(int x,int y,int w,int h,int ax,int ay,int aw,int ah)
        {
            Detail="geometry_changed";
            expected=new Difference {X=x,Y=y,W=w,H=h};
            actual=new Difference {X=ax,Y=ay,W=aw,H=ah};
        }
        internal void Geometry(int x,int y,int w,int h,uint dpi,int rw=0,int rh=0)
        {
            Fields["clientX"]=x; Fields["clientY"]=y;
            Fields["clientWidth"]=w; Fields["clientHeight"]=h; Fields["dpi"]=dpi;
            if (rw>0) { Fields["renderWidth"]=rw; Fields["renderHeight"]=rh; }
        }
        object Values(Difference d)
        {
            if (Detail=="dpi_changed") return d.Dpi;
            if (Detail=="cursor_changed") return new[]{d.X,d.Y};
            return new[]{d.X,d.Y,d.W,d.H};
        }

        internal CallTrace(DebugLog log,int id,long at)
        {
            this.log=log; Id=id; received=at;
            started=DateTime.UtcNow-TimeSpan.FromMilliseconds(Ms(Stopwatch.GetTimestamp()-at));
        }
        internal static double Ms(long ticks) { return Math.Round(ticks*1000.0/Stopwatch.Frequency,3); }
        internal double Since(long start) { return Ms(Stopwatch.GetTimestamp()-start); }
        internal void Enter()
        {
            entered=Stopwatch.GetTimestamp();
            Fields["dispatchMs"]=Ms(entered-received);
            Stage="validate";
        }
        internal void Leave() { Fields["executionMs"]=Since(entered); }
        internal void Capturing()
        {
            Stage="capture";
            captureStart=Stopwatch.GetTimestamp();
        }
        internal void Waiting()
        {
            Stage="wait_after";
            waitStart=Stopwatch.GetTimestamp();
        }
        Map Event(string name,long timestamp)
        {
            double offset=Ms(timestamp-received);
            return new Map {{"event",name},{"callId",Id},{"tool",tool},{"offsetMs",offset},
                {"utc",started.AddMilliseconds(offset).ToString("o",CultureInfo.InvariantCulture)}};
        }
        internal Map Start(string name,Map args)
        {
            tool=name;
            var row=Event("call.start",received);
            if (args==null) return row;
            if(name=="press_key"){
                // Record only bounded request values, even on validation failure.
                string module=args.Get("module") as string,desired=args.Get("desired") as string;
                if(module=="mwd" || module=="cloak")row["module"]=Fields["module"]=module;
                string key=args.Get("key") as string;
                bool moduleKey=key!=null && key.Length<=7 && System.Text.RegularExpressions.Regex.IsMatch(key,@"\A((Ctrl|Alt)\+)?F[1-8]\z");
                if((module!=null || moduleKey) && (desired=="active" || desired=="inactive"))row["desired"]=Fields["desired"]=desired;
                if(moduleKey)
                    row["moduleKey"]=Fields["moduleKey"]=key;
                if(args.Get("sourceFrameId") is int)row["sourceFrameId"]=args["sourceFrameId"];
                return row;
            }
            foreach (string key in new[]{"x","y","toX","toY","sourceFrameId","durationMs","holdMs","waitAfterMs","waitForActiveMs","dragMs","ticks","modifierLeadMs","modifierTailMs"})
                if (args.Get(key) is int) row[key]=args[key];
            var regions=args.Get("regions") as object[];
            if (regions!=null) row["regions"]=regions.Length;
            string profile=args.Get("profile") as string;
            if (profile!=null && profile.Length<=16 && CaptureProfiles.Choices.Contains(profile.ToUpperInvariant()))
                row["profile"]=profile.ToUpperInvariant();
            return row;
        }

        internal void BeginMove(int x,int y)
        {
            legStart=Stopwatch.GetTimestamp();
            if (moveStart!=0) return;
            moveStart=legStart;
            fromX=lastX=x; fromY=lastY=y;
        }
        internal void EndMove()
        {
            if (legStart==0) return;
            moveTicks+=Stopwatch.GetTimestamp()-legStart;
            legStart=0;
        }
        internal void AttemptMove() { moveAttempts++; }
        internal void Moved(int x,int y)
        {
            moves++; lastX=x; lastY=y;
        }
        internal void Input(string kind,int code,Exception failure)
        {
            if (count>=inputs.Length) return;
            if (Stage=="before_input") Stage="input";
            if (failure!=null && (kind=="key.up" || kind=="button.up")) Stage="release";
            var win=failure as Win32Exception;
            inputs[count++]=new InputStamp {At=Stopwatch.GetTimestamp(),Kind=kind,Code=code,
                Success=failure==null,Error=win==null?(int?)null:win.NativeErrorCode};
            if (failure==null) completed++;
        }
        static readonly HashSet<string> KnownReasons=new HashSet<string>((
            "combat_denied combat_scope combat_busy order_used order_revoked order_used_or_unavailable control_unavailable "+
            "session_closed read_previous_result session_limit wrong_run invalid_op request_conflict future_cursor "+
            "observation_only invalid_pid invalid_requestId invalid_durationSec invalid_after invalid_run invalid_op "+
            "focus_lost focus_paused hud_unrecognized hud_unstable unsupported_layout layout invalid_capture invalid_action "+
            "worker_failed worker_start_failed cancelled_or_escape huge_hud_observation_only fresh_full_frame_required "+
            "dscan_running stopped busy revoked expired combat_failed "+
            "drone_region_required drone_panel_missing drone_count_uncertain drone_check_unavailable check_drones_before_warp "+
            "confirm_active_target target_outside_control_range stop_drone_monitor_first invalid_guardWarp monitor_already_running "+
            "atlas_unavailable atlas_not_active invalid_bookmark_id invalid_bookmark_label name_field_not_ready "+
            "dscan_verify_360 dscan_alert invalid_interruptOnThreat dscan_header_missing fresh_preview_required english_ocr_missing verify_v_binding stop_dscan_first ocr_timeout invalid_intervalSeconds "+
            "already_held button_disabled button_lost buttons_disabled buttons_swapped cancelled cursor_outside_client "+
            "cursor_unavailable dpi_restore_failed dpi_unavailable drag_not_in_source drag_too_short duplicate_key duplicate_region "+
            "empty_or_failed_capture escape_stop escape_cancelled panic_stop eve_focus_timeout operator_mouse_active expected_object expired_cursor expired_frame focus_or_geometry_changed "+
            "geometry_unavailable get_cursor_required image_response_too_large input_still_held invalid_format invalid_kind invalid_render_size "+
            "invalid_speed invalid_ticks invalid_window_size key_lost key_still_held keys_disabled missing_pointer_guard modifier_held "+
            "modifier_lost mouse_button_held move_failed no_foreground_window operation_already_seen operator_input point_obstructed "+
            "pointer_moved control_lost profile_geometry_mismatch restart_session send_input_failed stale_cursor stale_frame target_not_in_output "+
            "target_not_in_source too_many_pixels uncalibrated_profile unexpected_field unknown_profile unknown_tool unsupported_click_modifier "+
            "unsupported_key wheel_disabled wrong_foreground_client wrong_process wrong_session modifier_requires_left_click "+
            "ui_not_ready module_profile_unrecognized module_slot_unbound verify_module_binding module_state_uncertain module_observation_changed module_cycle_ending module_press_open invalid_module invalid_desired "+
            "invalid_name invalid_profile invalid_x invalid_y invalid_toX invalid_toY invalid_holdMs invalid_durationMs invalid_dragMs invalid_burst invalid_fps "+
            "invalid_modifierLeadMs invalid_modifierTailMs modifier_required "+
            "focus_unavailable no_matching_window ambiguous_client unknown_shortcut unbound_shortcut incomplete_target shortcut_press_only invalid_command "+
            "invalid_moveAway move_away_requires_plain_left invalid_waitAfterMs invalid_waitForActiveMs invalid_regions invalid_keys invalid_key invalid_sourceFrameId invalid_sessionId "+
            "invalid_cursorId invalid_operationId invalid_modifier invalid_width invalid_height full_rejects_regions tabs_rejects_regions "+
            "profile_not_calibrated expected_regions_in_order").Split(' '),StringComparer.Ordinal);
        internal static string SafeReason(string reason)
        {
            if(String.IsNullOrEmpty(reason)) return null;
            if(reason.StartsWith("profile_not_calibrated:",StringComparison.Ordinal)) return "profile_not_calibrated";
            if(reason.StartsWith("expected_regions_in_order:",StringComparison.Ordinal)) return "expected_regions_in_order";
            return KnownReasons.Contains(reason)?reason:null;
        }
        internal void Fail(string reason,Exception ex,bool halted,bool releaseFailed)
        {
            failedAt=Stopwatch.GetTimestamp();
            EndMove();
            if (Stage=="capture" && captureStart!=0) Fields["captureMs"]=Ms(failedAt-captureStart);
            if (Stage=="wait_after" && waitStart!=0) Fields["waitedMs"]=Ms(failedAt-waitStart);
            Reason=SafeReason(reason)??(ex is Win32Exception?"win32_error":"internal_error");
            Status=moveAttempts!=0 || count!=0?"unconfirmed":"rejected";
            Halted=halted; ReleaseFailed=releaseFailed;
            var win=ex as Win32Exception;
            if (win!=null) NativeError=win.NativeErrorCode;
        }
        internal void Finish()
        {
            if (finished) return;
            finished=true;
            ended=Stopwatch.GetTimestamp();
            log.End(this);
        }
        internal void WriteTo(DebugLog sink)
        {
            bool down=false;
            int buttons=0,keys=0,wheel=0;
            for (int i=0;i<count;i++)
            {
                var e=inputs[i];
                var row=Event("input",e.At);
                row["action"]=e.Kind; row["code"]=e.Code; row["sent"]=e.Success;
                if (e.Success && e.Kind.EndsWith(".down",StringComparison.Ordinal)) down=true;
                if (e.Success)
                {
                    if (e.Kind=="wheel") wheel++;
                    else if (e.Kind.StartsWith("key.",StringComparison.Ordinal)) keys++;
                    else buttons++;
                }
                if (e.Error.HasValue) row["win32"]=e.Error;
                sink.Emit(row);
            }
            if (Reason!=null)
            {
                var guard=Event("guard.failed",failedAt==0?ended:failedAt);
                guard["stage"]=Stage; guard["reason"]=Reason;
                if (Detail!=null) guard["detail"]=Detail;
                if (Detail=="dpi_changed" || Detail=="cursor_changed" || Detail=="geometry_changed")
                {
                    guard["expected"]=Values(expected); guard["actual"]=Values(actual);
                }
                if (NativeError.HasValue) guard["win32"]=NativeError;
                sink.Emit(guard);
            }
            var result=Event("call.finish",ended);
            foreach (var kv in Fields) result[kv.Key]=kv.Value;
            if (moveStart!=0)
            {
                result["from"]=new[]{fromX,fromY}; result["lastPosition"]=new[]{lastX,lastY};
                result["moveMs"]=Ms(moveTicks);
                result["moveAttempts"]=moveAttempts; result["completedMoves"]=moves;
            }
            result["status"]=Status; result["reason"]=Reason; result["stage"]=Stage;
            result["inputEvents"]=completed+moves; result["inputAttempts"]=count+moveAttempts;
            result["buttonEvents"]=buttons; result["keyEvents"]=keys; result["wheelEvents"]=wheel;
            result["releaseSucceeded"]=!ReleaseFailed;
            result["cleanup"]=ReleaseFailed?"failed":down?"released":"not_needed";
            result["halted"]=Halted; result["delivery"]=Delivery;
            result["serverMs"]=Ms(ended-received);
            if(Failed && Detail!=null)result["detail"]=Detail;
            sink.Emit(result,Failed);
        }
    }
}
