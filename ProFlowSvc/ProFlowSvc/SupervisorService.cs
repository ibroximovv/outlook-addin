using System.ServiceProcess;
using CommonUtils;
using CommonUtils.SharedServices;

namespace ProFlowSvc;

/// <summary>
/// Real: ProFlowSvc/Service1.cs : ServiceBase — servis "ProFlowSvc", LocalSystem, SCM boshqaradi.
/// Mock: xuddi shunday ServiceBase; ichki mantiq Program'dagi umumiy yadroda (StartSupervisor/StopSupervisor/Execute),
/// konsol rejimi ham aynan shu yadroni ishlatadi.
/// Qoida: On... metodlari SCM'ning boshqaruv thread'ida chaqiriladi — ular TEZ qaytishi kerak, og'ir ish fonga beriladi.
/// </summary>
internal sealed class SupervisorService : ServiceBase
{
    // SCM qaysi buyruqlarni yuborishi mumkinligini shu yerda e'lon qilamiz.
    public SupervisorService()
    {
        ServiceName = AgentInfo.ServiceName; // sc create dagi nom bilan bir xil bo'lishi shart
        CanStop = true;                       // sc stop / Services oynasidagi Stop
        CanShutdown = true;                   // kompyuter o'chayotganda OnShutdown chaqirilsin
        CanPauseAndContinue = false;          // real agentda Pause yo'q
        CanHandleSessionChangeEvent = true;   // logon/logoff/lock/unlock hodisalari OnSessionChange'ga kelsin
    }

    // SCM "start" — ~30 s ichida qaytishi kerak; StartSupervisor hammasini fonda boshlab darhol qaytadi.
    // args — bu 'sc start ProFlowSvc ...' parametrlari; -ip esa binPath orqali Main(args) ga keladi.
    // Servis rejimida buyruqlar OnCustomCommand orqali keladi — named pipe kerak emas.
    protected override void OnStart(string[] args) => Program.StartSupervisor(withCommandPipe: false);

    // SCM "stop" — agent o'ldiriladi, qayta ishga tushirilmaydi.
    protected override void OnStop() => Program.StopSupervisor();

    // Kompyuter o'chayotganda OnStop emas, shu chaqiriladi — xuddi shunday tartibli to'xtatamiz.
    protected override void OnShutdown() => Program.StopSupervisor();

    // Real: agent ServiceController.ExecuteCommand(int) yuboradi -> SCM shu metodni chaqiradi (128..255).
    // Sinash: admin PowerShell'da  sc.exe control ProFlowSvc 130
    // Kill/launch bir necha soniya oladi — SCM thread'ini band qilmaslik uchun fonga beramiz.
    protected override void OnCustomCommand(int command) =>
        Task.Run(() => Program.Execute((HostService.Commands)command));

    // Real: sessiya hodisalari agentga uzatiladi (-isLogon LOGON|UNLOCK). Bu ham fonga — agentni o'ldirish vaqt oladi.
    protected override void OnSessionChange(SessionChangeDescription changeDescription) =>
        Task.Run(() => Program.OnSessionEvent(changeDescription.Reason, changeDescription.SessionId));
}
