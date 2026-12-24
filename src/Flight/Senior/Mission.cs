using System;
using System.Collections.Generic;

namespace EveOS
{
    // Append-only within one trainer exercise. No model text, frames or input handles.
    sealed class MissionEvent
    {
        public string Kind,Position;
        public long At;
    }

    sealed class Mission
    {
        public string Id=Guid.NewGuid().ToString("N");
        public string Origin=RoutePanel.Station,Ship=RoutePanel.Ship,SystemName="Simbeloud";
        public bool Combat=false;
        public int SystemChanges=0;
        public List<MissionEvent> Events=new List<MissionEvent>();

        // Rebuild the projection after loading the encrypted profile. The simulator's
        // actual position and the last confirmed observation deliberately differ.
        internal string State="new",Position="HOME",LastSeen;
        internal long SeenAt;
        internal void Restore()
        {
            PilotProgram.Verify(Origin==RoutePanel.Station && Ship==RoutePanel.Ship && SystemName=="Simbeloud" &&
                !Combat && SystemChanges==0 && Id!=null && Id.Length==32 && Events.Count>0,"invalid_mission");
            State="new";Position="HOME";LastSeen=null;SeenAt=0;
            foreach(var item in Events) Apply(item);
        }
        void Apply(MissionEvent e)
        {
            bool pending=State=="UNDOCK" || State=="DOCK";
            switch(e.Kind) {
                case "UNDOCK": if(State!="new") break; State=e.Kind;return;
                case "DOCK": if(State!="manual") break; State=e.Kind;return;
                case "move":
                    if(State!="manual" || (e.Position!="SUN" && e.Position!="HOME" && e.Position!="AWAY")) break;
                    Position=e.Position;return;
                case "observed":
                    if(!pending || e.Position!=Position) break;
                    LastSeen=Position;SeenAt=e.At;return;
                case "confirmed":
                    if(!pending || e.Position!=(State=="UNDOCK"?"OUTSIDE":"HOME") || Position=="AWAY") break;
                    LastSeen=Position=e.Position;SeenAt=e.At;
                    State=Position=="HOME"?"complete":"manual";return;
                case "outside_system":
                    if(State!="DOCK" || Position!="AWAY") break;
                    State="manual";return;
                case "uncertain": case "stopped":
                    if(!pending) break;
                    State=e.Kind;return;
            }
            throw new InvalidOperationException("invalid_mission_history");
        }
        internal void Add(string kind,long now,string position=null)
        {
            var item=new MissionEvent{Kind=kind,At=now,Position=position};
            Apply(item);Events.Add(item);
        }
        internal RoutePanel Begin(string goal,long now)
        {
            Add(goal,now);
            var brief=new {
                mission_id=Id,revision=Events.Count,ship=Ship,origin=Origin,system=SystemName,
                limits=new {system_changes=SystemChanges,combat=Combat},
                objective=goal,undock_confirmed=goal=="DOCK",
                last_confirmed_position=LastSeen,age_seconds=SeenAt==0?(long?)null:Math.Max(0,now-SeenAt),
                task=goal=="DOCK"?"Проверь текущее положение после ручного управления. Вернись только на исходную станцию. Если уже дома, подтверди без ввода.":
                    "Сверь исходную станцию и корабль. Выполни только выход из ангара."
            };
            return new RoutePanel(Json.Encode(brief),Position,goal);
        }
        internal string Finish(PanelLink link,bool failed,long now)
        {
            var r=link.Route;
            bool verified=!failed && !link.Locked && !link.Stopping && !link.Attached && r.Identified;
            if(r.Identified) Add("observed",r.BeforeAt,r.Position);
            if(verified && link.Done && !r.Away && (r.Home || r.Attempted && r.AfterAt>0)) {
                Add("confirmed",r.Home?r.BeforeAt:r.AfterAt,r.Result);
                if(State=="manual") return "Малая подтвердила UNDOCK. Пилот остановлен. Перемести корабль вручную через /move sun и передай новой Малой командой /return.";
                return (r.Home?"Новая Малая увидела ангар. Повторный клик не нужен.":
                    "Новая Малая увидела "+r.Position+" и подтвердила DOCK.")+" "+Ship+" дома, "+Origin+". Завершить упражнение — /end.";
            }
            if(verified && r.Away && !r.Attempted) {
                Add("outside_system",now);
                return "Обнаружена другая система. Ввод запрещён. Цель возврата сохранена. Перемести корабль через /move sun или закончи упражнение через /end.";
            }
            Add(r.Attempted || link.Locked?"uncertain":"stopped",now);
            return (State=="uncertain"?"Исход действия неизвестен.":"Этап остановлен без подтверждения.")+
                " Повтора не будет. Закрыть учебную миссию — /end.";
        }
        internal string Summary(long now)
        {
            string label=State=="manual"?"ожидает передачи":State=="complete"?"завершена":
                State=="uncertain"?"исход неизвестен":State=="stopped"?"остановлена":State;
            return " Миссия "+Id.Substring(0,8)+" №"+Events.Count+" · "+label+". "+Ship+" · "+Origin+
                ". Без боя и смены системы."+(LastSeen==null?"":" Последняя проверка "+LastSeen+" ("+Math.Max(0,now-SeenAt)+" с назад).")+
                (State=="manual"?" Жду /move sun, /move home, /move away или /return.":"");
        }
    }
}
