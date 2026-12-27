using System;
using System.IO;
using System.Text.RegularExpressions;

namespace EveOS
{
    static partial class SeniorProgram
    {
        // Every executable that keeps the shared input channel open. DirectPilot adds its
        // profile and version to the name, for example EveOS.DirectPilot.Profile.v4.
        internal static bool InputServer(string process)
        {
            return Regex.IsMatch(process??"",@"\AEveOS(?:\.(?:DirectPilot|Mouse|Click|Hover|Pointer)(?:\..+)?)?\z",
                RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        }
        static Vault OpenVault() { return OpenVault(Home); }
        static Vault OpenVault(string folder)
        {
            const int SharingViolation=unchecked((int)0x80070020);
            try { return new Vault(folder); }
            catch(IOException e) {
                if(e.HResult!=SharingViolation) throw;
                throw new IOException("senior_busy",e);
            }
        }
        // One text per cause. Full paths and account data stay out of the console.
        internal static string HostProblem(Exception error)
        {
            switch(error.Message) {
                case "input_host_busy": return "input_host_busy / Канал ввода EveOS держит другой процесс. Заверши сессию пилота или полёт и повтори.";
                case "senior_busy": return "senior_busy / Профиль Старшей занят другой запущенной службой. Останови её и повтори.";
                case "input_host_locked": case "desktop_locked":
                    return error.Message+" / Прошлый ввод завершился без подтверждения. Осмотри игру, затем Run-Flight.cmd --recover.";
                case "unresolved_previous_mission":
                    return "unresolved_previous_mission / Прошлое поручение закрылось без итога. Осмотри игру, затем Run-Flight.cmd --recover.";
                case "profile_missing": return "profile_missing / Нет привязки Telegram. Сначала Run-Senior.cmd --setup.";
            }
            var missing=error as FileNotFoundException;
            if(missing!=null) return "file_missing / Не найден файл "+Path.GetFileName(missing.FileName??"")+".";
            if(error is IOException) return "io_error / Не удалось прочитать или записать локальный файл. Код 0x"+error.HResult.ToString("X8")+".";
            return PilotRpc.Safe(error.Message);
        }
    }
}
