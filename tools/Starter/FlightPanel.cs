using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media;

namespace EveOS.Starter
{
    internal sealed partial class Starter
    {
        FlightTest flight;
        string flightError;
        bool rebuild,flightBusy,flightRunning;

        void LoadFlight()
        {
            flight=null;flightError=null;
            try{
                flight=FlightTest.Read(Root);
                rebuild=flight!=null && !flight.Prepared;
            }catch(Exception ex){flightError=ex.Message;}
            trial.Caption=flight==null?"Версия для проверки":flight.Title;
            list.Items.Refresh();
        }
        void RefreshFlight()
        {
            bool present=flight!=null,verified=present && flight.Folder!=null && flightError==null;
            bool ready=present && !flightBusy && !flightRunning && !backgroundBusy;
            var tint=(Brush)window.Resources["Mint"];
            var title=Label("TrialVersion");
            title.Text=present?flight.Title:"Испытание PR";
            title.ToolTip=present?flight.Commit:null;
            var state=Label("DeliveryState");
            state.Text=flightBusy?"Идёт проверка…":flightRunning?"Сессия открыта":
                flightError!=null?"Проверка не пройдена":!present?"Нет подготовленной версии":
                verified?"Версия подтверждена":rebuild?"Ожидает доставки":"Доставлено · проверьте версию";
            state.Foreground=verified?tint:flightError!=null?Brushes.LightSalmon:Brushes.Wheat;
            Label("FlightNote").Text=flightError??(!present?"После подготовки PR нажмите «Обновить».":
                verified?"Откроется новая сессия Малой. Перед запуском файлы будут проверены ещё раз.":
                "Отдельная сборка для испытания. Текущая сессия и основная папка пилота сохраняются.");
            Label("FlightNote").ToolTip=flightError??(verified?flight.Folder:null);
            for(int i=0;i<FlightTest.Servers.Length;i++){
                var text=Label("File"+i);
                text.Text=verified?Path.GetFileName(flight.Components[i]):"—";
                text.ToolTip=verified?flight.Components[i]:null;
                Label("Mark"+i).Text=verified?"✓":"·";
                Label("Mark"+i).Foreground=verified?tint:Brushes.LightSlateGray;
            }
            ButtonByName("ReloadFlight").IsEnabled=!flightBusy && !flightRunning;
            var deliver=ButtonByName("Deliver");
            deliver.Content=verified?"Собрать заново":present && rebuild?"Доставить и проверить":"Проверить версию";
            deliver.IsEnabled=ready;
            var start=ButtonByName("LaunchFlight");
            start.Content=present?"Запустить PR #"+flight.Number:"Запустить";
            start.IsEnabled=ready && verified;
        }
        async void RunFlight(bool launchPilot)
        {
            var test=flight;
            if(test==null || flightBusy || flightRunning || backgroundBusy)return;
            string confirmed=test.Folder;
            if(launchPilot && confirmed==null)return;
            bool deliver=!launchPilot && (rebuild || confirmed!=null);
            var dispatcher=window.Dispatcher;
            flightError=null;
            flightBusy=backgroundBusy=true;
            try{
                RefreshFlight();
                string task=test.Title+(deliver?"  ·  доставка и сборка":"  ·  проверка перед запуском");
                Log(task);Status(task,false);
                await Task.Run(()=>test.Prepare(deliver,line=>{
                    if(!dispatcher.HasShutdownStarted)dispatcher.BeginInvoke(new Action(()=>Log(line)));
                }));
                if(launchPilot && confirmed!=test.Folder)throw new InvalidDataException("Сборка сменилась. Проверьте версию заново.");
                rebuild=false;
                Status(test.Title+"  ·  версия подтверждена, 4 из 4 компонентов",false);
                if(!launchPilot)return;
                var pilot=all.Single(r=>r.Name=="Start-Astra-Mouse");
                var info=StartInfo(pilot,pilot.Options.Single(m=>m.Args=="--debug"),false,test.Folder);
                Log(test.Title+"  ·  запуск из "+test.Folder);
                flightBusy=backgroundBusy=false;flightRunning=true;
                RefreshActions();
                Status(test.Title+"  ·  новая сессия в отдельном терминале",false);
                int code=await Task.Run(()=>ExecuteProcess(info,Log));
                Status(test.Title+"  ·  код выхода "+code,code!=0);
            }catch(Exception ex){
                flightError=ex.GetBaseException().Message;rebuild=true;
                Log(flightError);Status(flightError,true);Expand(true);
            }finally{
                if(flightBusy)backgroundBusy=false;
                flightBusy=false;flightRunning=false;
                RefreshActions();
            }
        }
    }
}
