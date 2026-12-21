using System.ServiceProcess;
using CommonUtils;
using CommonUtils.SharedServices;

namespace ProFlowSvc;

/// <summary>
/// Real: ProFlowSvc/Service1.cs : ServiceBase — servis "ProFlowSvc", LocalSystem.
/// Mantiq Program'dagi umumiy yadroda. On... metodlari SCM thread'ida — TEZ qaytishi kerak, og'ir ish fonga.
/// </summary>
internal sealed class SupervisorService : ServiceBase
{
    public SupervisorService()
    {
        ServiceName = AgentInfo.ServiceName;
        CanStop = true;
        CanShutdown = true;
        CanHandleSessionChangeEvent = true;
    }

    // -ip binPath orqali Main(args) ga keladi.
    protected override void OnStart(string[] args) => Program.StartSupervisor();

    protected override void OnStop() => Program.StopSupervisor();

    // Kompyuter o'chayotganda OnStop emas, shu chaqiriladi.
    protected override void OnShutdown() => Program.StopSupervisor();

    // 128..255. Sinash: sc.exe control ProFlowSvc 130
    protected override void OnCustomCommand(int command) =>
        Task.Run(() => Program.Execute((HostService.Commands)command));

    protected override void OnSessionChange(SessionChangeDescription changeDescription) =>
        Task.Run(() => Program.OnSessionEvent(changeDescription.Reason, changeDescription.SessionId));
}
