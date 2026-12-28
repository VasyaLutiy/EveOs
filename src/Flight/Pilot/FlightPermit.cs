using System;

namespace EveOS
{
    // One claim per explicit order. Only the director can retire a completed claim.
    sealed class FlightPermit
    {
        readonly object gate=new object();
        readonly Func<string,PilotChannel> grant;
        readonly Action prepare;
        long validUntil,effectsAtStart;
        bool ended;
        readonly Action<string> audit;
        PilotChannel channel;
#if DIRECT_PILOT
        internal string ControlLossReason { get { lock(gate) return channel==null?null:channel.ControlLossReason; } }
        internal bool FocusPaused { get { lock(gate) return channel!=null && channel.FocusPaused; } }
        internal bool PausedAfterInput { get { lock(gate) return channel!=null && channel.PausedAfterInput; } }
        internal Foreground Front { get { lock(gate) return channel==null?null:channel.Front; } }
#endif
        internal readonly InputAuthority Owner;
        internal volatile bool Revoked,Used,Manual;
        internal FlightPermit(InputAuthority owner,Func<string,PilotChannel> issue,Action<string> log,Action preflight=null)
        {
            Owner=owner;grant=issue;audit=log;prepare=preflight;
            validUntil=Owner.ClockMs+InputAuthority.FlightTimeoutMs;
        }
        internal bool Claim(bool mission=false)
        {
            lock(gate) {
                if(Used || Revoked || Owner.Mode!=ControlMode.Paused) return false;
                Used=true;ended=false;effectsAtStart=Owner.Effects;
                audit(mission?"order pilot_mission":"order "+FlightStage.Order);
                return true;
            }
        }
        internal FlightStage Open(string turn,PanelLink link)
        {
            return new FlightStage(OpenChannel(turn,link),link,audit);
        }
        internal MissionStage OpenMission(string turn,PanelLink link)
        {
            PilotProgram.Verify(link.MissionOrder!=null && RolePolicy.Current.Dispatch,"mission_denied");
            return new MissionStage(OpenChannel(turn,link),link,audit,RolePolicy.Current);
        }
        PilotChannel OpenChannel(string turn,PanelLink link)
        {
            // A slow window lookup must not delay local revocation or the Telegram loop.
            if(prepare!=null && !Revoked && !link.Stopping) prepare();
            lock(gate) {
                PilotProgram.Verify(Used && !ended && !Revoked && !link.Stopping && channel==null &&
                    Owner.ClockMs<validUntil && Owner.Mode==ControlMode.Paused,"not_armed");
                channel=grant(turn);
                // Granting the channel must not buy another five seconds of stale contact.
                if(!Owner.Heartbeat(channel,validUntil)) {
                    Stop(false);
                    throw new InvalidOperationException("link_expired");
                }
                return channel;
            }
        }
        internal void Pulse() { Pulse(Owner.ClockMs); }
        internal void Pulse(long receivedAt)
        {
            lock(gate) {
                if(Revoked) return;
                long stamp=Owner.ClockMs;
                long next=receivedAt+InputAuthority.FlightTimeoutMs;
                if(receivedAt>stamp || stamp>=next || (Used && (stamp>=validUntil ||
                    (channel!=null && Owner.Mode==ControlMode.Pilot && !Owner.Heartbeat(channel,next))))) {
                    Stop(false);return;
                }
                validUntil=next;
            }
        }
        internal void Stop(bool takeover)
        {
            lock(gate) {
                Revoked=true;Manual|=takeover;
                if(Manual) Owner.TakeOver();else Owner.Pause();
            }
        }
        // Revoked first: no late order can open a channel while the process is leaving.
        internal void Close()
        {
            lock(gate) { Revoked=true;Owner.Shutdown(); }
        }
        internal void End()
        {
            lock(gate) {
                if(Manual) Owner.TakeOver();else Owner.Pause();
                audit("closed "+Owner.Mode+" effects="+(Owner.Effects-effectsAtStart));
                ended=true;
            }
        }
        // After the worker has exited, discard the channel. Never renew a revoked lease.
        internal bool Retire()
        {
            lock(gate) {
                if(!Used || !ended || Manual || Revoked || Owner.Mode!=ControlMode.Paused) return false;
                channel=null;
                Used=false;
                return true;
            }
        }
    }
}
