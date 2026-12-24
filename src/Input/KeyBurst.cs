using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // The input thread remains responsible for the key and guards. This worker only reads pixels.
    sealed class KeyBurst
    {
        readonly int duration,fps,slots;
        readonly RegionSpec region;
        readonly string format;
        readonly Stopwatch elapsed=new Stopwatch();
        readonly List<object> frames=new List<object>();
        readonly List<object> content=new List<object>{null};
        long bytes;
        internal KeyBurst(Map options,RegionSpec crop,string encoding)
        {
            options.Only("durationMs fps");
            duration=options.Num("durationMs",100,3000,3000);
            fps=options.Num("fps",1,10,10);
            slots=(duration*fps+999)/1000;
            region=crop;format=encoding;
        }
        int Due(int slot) {return (slot*1000+fps-1)/fps;}
        void Sample(Device view,int previous,CancellationToken token)
        {
            var window=view as EveWindow;
            if(window!=null) window.Enter();
            try {
                int slot=0;
                var rect=region.Bounds;
                while(slot<slots) {
                    int wait=Due(slot)-(int)elapsed.ElapsedMilliseconds;
                    if(wait>0) { token.WaitHandle.WaitOne(wait);token.ThrowIfCancellationRequested();continue; }
                    token.ThrowIfCancellationRequested();
                    long start=elapsed.ElapsedMilliseconds;
                    if(start>=duration) break;
                    // Never catch up by duplicating a frame or sending clustered captures.
                    slot=Math.Max(slot,(int)(start*fps/1000));
                    using(var frame=view.Capture()) {
                        long captured=elapsed.ElapsedMilliseconds;
                        token.ThrowIfCancellationRequested();
                        using(var part=rect.Width==frame.Width && rect.Height==frame.Height?null:
                            frame.Clone(rect,PixelFormat.Format32bppRgb))
                        using(var buffer=new MemoryStream()) {
                            (part??frame).Save(buffer,format=="jpeg"?ImageFormat.Jpeg:ImageFormat.Png);
                            bytes+=buffer.Length;
                            if(bytes>24000000) throw new InvalidOperationException("image_response_too_large");
                            int index=frames.Count;
                            frames.Add(new {frameId=previous+index+1,imageIndex=index,slot,scheduledMs=Due(slot),
                                startedMs=start,capturedMs=captured,bytes=buffer.Length});
                            content.Add(new {type="image",mimeType="image/"+format,
                                data=Convert.ToBase64String(buffer.GetBuffer(),0,(int)buffer.Length)});
                        }
                    }
                    slot++;
                }
                if(frames.Count==0) throw new InvalidOperationException("empty_or_failed_capture");
            } finally {if(window!=null) window.Leave();}
        }
        internal object Run(Device device,KeyPress press,PointerMotion pointer,int x,int y,CancellationToken token,
            CallTrace trace,string sessionId,string operationId,int sourceFrameId,ref int counter)
        {
            Device view=device is EveWindow?((EveWindow)device).CaptureView():device;
            int previous=counter;
            Exception failure=null;
            using(var start=new ManualResetEventSlim())
            using(var ready=new ManualResetEventSlim())
            using(var stop=CancellationTokenSource.CreateLinkedTokenSource(token)) {
                var worker=new Thread(delegate() {
                    try {
                        ready.Set();
                        start.Wait(stop.Token);
                        Sample(view,previous,stop.Token);
                    } catch(Exception e) {
                        if(!stop.IsCancellationRequested) { failure=e;stop.Cancel(); }
                    }
                }) {IsBackground=true,Name="EveOS key capture"};
                worker.Start();
                try {
                    ready.Wait(token);
                    press.Run(device,pointer,x,y,stop.Token,()=>{elapsed.Start();start.Set();});
                    if(trace!=null) trace.Capturing();
                    while(worker.IsAlive) pointer.WaitAt(x,y,10,stop.Token);
                    // The last slot starts before the end of the requested interval.
                    int remaining=duration-(int)elapsed.ElapsedMilliseconds;
                    if(remaining>0) pointer.WaitAt(x,y,remaining,stop.Token);
                } catch(OperationCanceledException e) {
                    if(failure!=null && e.Message!="escape" && e.Message!="escape_cancelled") throw failure;
                    throw;
                } finally {
                    // KeyPress.Run has already released the key before we wait for any capture.
                    stop.Cancel();
                    worker.Join();
                }
            }
            if(failure!=null) throw failure;
            pointer.CheckAt(x,y,token);
            press.VerifyReleased(device);
            counter+=frames.Count;
            var rect=region.Bounds;
            var meta=new {mode="mouse",sessionId,operationId,sourceFrameId,frameId=counter,status="captured",
                inputCompleted=press.InputCompleted,holdCompleted=press.HoldCompleted,releaseSucceeded=true,
                key=press.Name,holdMs=press.HoldMs,heldMs=press.HeldMs,keyPressMs=press.ElapsedMs,
                completedSteps=1,completedPresses=1,inputEvents=press.Events,keyEvents=press.Events,
                completedMoves=0,buttonEvents=0,wheelEvents=0,visualConfirmed=false,visualStatus="not_checked",
                clientWidth=device.Width,clientHeight=device.Height,dpi=device.Dpi,imageBytes=bytes,
                burst=new {origin="primary_key_down",durationMs=duration,fps,requestedFrames=slots,
                    capturedFrames=frames.Count,missedFrames=slots-frames.Count,elapsedMs=elapsed.ElapsedMilliseconds,
                    region=new {name=region.Name,x=rect.X,y=rect.Y,width=rect.Width,height=rect.Height},frames}};
            content[0]=new {type="text",text=Json.Encode(meta)};
            if(trace!=null) {
                trace.Status="captured";trace.Fields["frameId"]=counter;
                trace.Fields["imageBytes"]=bytes;trace.Fields["burstFrames"]=frames.Count;
                trace.Fields["burstMissed"]=slots-frames.Count;
                trace.Fields["pixels"]=(long)rect.Width*rect.Height*frames.Count;
            }
            return new {content,isError=false};
        }
    }
}
