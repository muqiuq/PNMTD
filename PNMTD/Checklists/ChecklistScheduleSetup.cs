namespace PNMTD.Checklists;

/// <summary>
/// The checklists' assignments, scheduler, reminders and sensors (docs/checklists-plan.md §6, §7), and keeping runs (§10.3): the services,
/// the observers that follow a run's changes, and the e-mails' writers. The scheduler's timer is registered with the monitoring tasks
/// (BackgroundTasks:Enabled).
/// </summary>
public static class ChecklistScheduleSetup
{
    public static IServiceCollection AddChecklistSchedule(this IServiceCollection services)
    {
        services.AddSingleton<ChecklistSensors>();
        services.AddSingleton<ChecklistScheduler>();
        services.AddSingleton<ChecklistKeeping>();
        services.AddSingleton<ChecklistSchedulerTask>();
        services.AddScoped<ChecklistAssignmentService>();
        services.AddScoped<ChecklistDays>();
        services.AddSingleton<IChecklistRunObserver, ChecklistSensorObserver>();
        services.AddSingleton<IChecklistRunObserver, ChecklistProblemObserver>();
        services.AddSingleton<Notifications.IUserNotificationRenderer, ChecklistOpensNotice>();
        services.AddSingleton<Notifications.IUserNotificationRenderer, ChecklistDueSoonNotice>();
        services.AddSingleton<Notifications.IUserNotificationRenderer, ChecklistOverdueNotice>();
        services.AddSingleton<Notifications.IUserNotificationRenderer, ChecklistProblemNotice>();
        return services;
    }
}
