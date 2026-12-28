using System;
using System.Globalization;
using System.IO;
using System.Reflection;

namespace TempSweep
{
    /// <summary>
    /// The weekly report: a task in Windows' own Task Scheduler that opens this window on Mondays. The app
    /// keeps nothing running for it, and it needs no admin rights. Windows holds the only record of it, so
    /// removing the task there turns the tick off here too.
    /// </summary>
    public static class Schedule
    {
        public static string TaskName = "TempSweep weekly report";      // a test uses another name

        // Values of the Task Scheduler interface.
        const int WeeklyTrigger = 3, RunProgram = 0, Monday = 2, CreateOrUpdate = 6, AsLoggedOnUser = 3, NormalPriority = 5;

        static string ThisExe { get { return Assembly.GetExecutingAssembly().Location; } }

        static dynamic Connect()
        {
            dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
            service.Connect();
            return service;
        }

        /// <summary>True when Windows will open this exe. A task left by a copy in another folder does not count.</summary>
        public static bool IsOn()
        {
            try
            {
                dynamic task = Connect().GetFolder("\\").GetTask(TaskName);
                string path = task.Definition.Actions.Item(1).Path;
                return task.Enabled && string.Equals(path.Trim('"'), ThisExe, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }     // there is no such task
        }

        public static void TurnOn()
        {
            dynamic service = Connect();
            dynamic task = service.NewTask(0);
            task.RegistrationInfo.Description = "Opens TempSweep on its Agents page. Turn it off there, or delete this task.";

            dynamic monday = task.Triggers.Create(WeeklyTrigger);
            // Next week's when today is Monday: a start in the past could open the app at once.
            DateTime first = DateTime.Today.AddDays(1);
            while (first.DayOfWeek != DayOfWeek.Monday) first = first.AddDays(1);
            monday.StartBoundary = first.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T10:00:00";
            monday.DaysOfWeek = Monday;
            monday.WeeksInterval = 1;

            dynamic run = task.Actions.Create(RunProgram);
            run.Path = "\"" + ThisExe + "\"";
            run.Arguments = "--weekly";
            run.WorkingDirectory = Path.GetDirectoryName(ThisExe);

            task.Settings.StartWhenAvailable = true;            // the PC was off at ten
            task.Settings.DisallowStartIfOnBatteries = false;
            task.Settings.StopIfGoingOnBatteries = false;
            task.Settings.ExecutionTimeLimit = "PT0S";          // Windows would close the window after three days
            task.Settings.MultipleInstances = 0;                // last week's window may still be open
            task.Settings.Priority = NormalPriority;
            service.GetFolder("\\").RegisterTaskDefinition(TaskName, task, CreateOrUpdate, null, null, AsLoggedOnUser, null);
        }

        public static void TurnOff()
        {
            try { Connect().GetFolder("\\").DeleteTask(TaskName, 0); }
            catch (FileNotFoundException) { }       // somebody removed it in Task Scheduler
        }
    }
}
