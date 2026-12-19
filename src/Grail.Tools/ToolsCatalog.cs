using Grail.Core.Antigravity;
using Grail.Core.BrowserCopilot;
using Grail.Core.DelegatedWorker;
using Grail.Core.Elevated;
using Grail.Core.FileNavigation;
using Grail.Core.Files;
using Grail.Core.Integrations;
using Grail.Core.Maintenance;
using Grail.Core.OsCopilot;
using Grail.Core.Power;
using Grail.Core.Settings;
using Grail.Core.Snapshot;
using Grail.Core.Tools;
using Grail.Core.UiAutomation;
using Grail.Core.Vision;
using Grail.Core.Web;
using Grail.Tools.Actions;
using Grail.Tools.BrowserCopilot;
using Grail.Tools.DelegatedWorker;
using Grail.Tools.Elevated;
using Grail.Tools.FileNavigation;
using Grail.Tools.Integrations;
using Grail.Tools.Files;
using Grail.Tools.Maintenance;
using Grail.Tools.OsCopilot;
using Grail.Tools.Remote;
using Grail.Tools.Settings;
using Grail.Tools.Snapshot;
using Grail.Tools.System;
using Grail.Tools.UiAutomation;
using Grail.Tools.Vision;
using Grail.Tools.Web;

namespace Grail.Tools;

public static class ToolsCatalog
{
    public const string Platform = "windows";

    public static ToolRegistry CreateReadOnlyRegistry() =>
        new([
            new GetSystemStatusTool(),
            new ListProcessesTool(),
            new ListServicesTool()
        ]);

    public static ToolRegistry CreateDefaultRegistry(
        SystemSnapshotService? snapshotService = null,
        AntigravityCliService? antigravityCliService = null,
        ReversibleSettingsService? settingsService = null,
        ElevatedHelperClientService? elevatedHelperService = null,
        UiAutomationService? uiAutomationService = null,
        FileNavigationService? fileNavigationService = null,
        SystemPowerService? powerService = null,
        FileOperationsService? fileOperationsService = null,
        WebService? webService = null,
        ScreenVisionService? screenVisionService = null,
        MaintenanceService? maintenanceService = null,
        CopilotEyesCoordinator? copilotEyesCoordinator = null,
        BrowserCopilotService? browserCopilotService = null,
        OsCopilotService? osCopilotService = null,
        DelegatedWorkerService? delegatedWorkerService = null,
        RustDeskService? rustDeskService = null,
        EmailCalendarService? emailCalendarService = null)
    {
        var tools = new List<IAgentTool>
        {
            new GetSystemStatusTool(),
            new ListProcessesTool(),
            new ListServicesTool(),
            new ReadEventLogTool(),
            new ListInstalledAppsTool(),
            new ListStartupItemsTool(),
            new StartAppTool(),
            new KillProcessTool()
        };

        if (snapshotService is not null)
        {
            tools.Add(new CaptureSystemSnapshotTool(snapshotService));
            tools.Add(new CompareSystemSnapshotsTool(snapshotService));
            tools.Add(new VerifySnapshotChainTool(snapshotService));
        }

        if (antigravityCliService is not null)
        {
            tools.Add(new RunAntigravityCliTool(antigravityCliService));
        }

        if (settingsService is not null)
        {
            tools.Add(new ListWindowsSettingsTool(settingsService));
            tools.Add(new SetWindowsSettingTool(settingsService));
            tools.Add(new UndoWindowsSettingTool(settingsService));
        }

        if (elevatedHelperService is not null)
        {
            tools.Add(new ElevatedHelperTool(elevatedHelperService));
        }

        if (uiAutomationService is not null)
        {
            tools.Add(new UiListWindowsTool(uiAutomationService));
            tools.Add(new UiGetWindowControlsTool(uiAutomationService));
            tools.Add(new UiClickControlTool(uiAutomationService));
            tools.Add(new UiSetControlTextTool(uiAutomationService));
            tools.Add(new UiCaptureScreenshotFallbackTool(uiAutomationService));
            tools.Add(new UiComputerUseFallbackTool(uiAutomationService));
        }

        if (fileNavigationService is not null)
        {
            tools.Add(new ListDirectoryTool(fileNavigationService));
            tools.Add(new SearchFilesTool(fileNavigationService));
            tools.Add(new GetFileInfoTool(fileNavigationService));
            tools.Add(new OpenInExplorerTool(fileNavigationService));
        }

        if (powerService is not null)
        {
            tools.Add(new SuspendPcTool(powerService));
        }

        if (fileOperationsService is not null)
        {
            tools.Add(new ReadFileTool(fileOperationsService));
            tools.Add(new WriteFileTool(fileOperationsService));
            tools.Add(new RenameFileTool(fileOperationsService));
            tools.Add(new MoveFileTool(fileOperationsService));
            tools.Add(new CopyFileTool(fileOperationsService));
            tools.Add(new DeleteFileTool(fileOperationsService));
            tools.Add(new ListQuarantineTool(fileOperationsService));
            tools.Add(new RestoreQuarantinedFileTool(fileOperationsService));
            tools.Add(new PurgeQuarantinedFileTool(fileOperationsService));
        }

        if (webService is not null)
        {
            tools.Add(new WebSearchTool(webService));
            tools.Add(new WebFetchTool(webService));
            tools.Add(new OpenUrlTool(webService));
        }

        if (screenVisionService is not null)
        {
            tools.Add(new CaptureScreenTool(screenVisionService));
        }

        if (copilotEyesCoordinator is not null)
        {
            tools.Add(new GetScreenContextTool(copilotEyesCoordinator));
        }

        if (browserCopilotService is not null)
        {
            tools.Add(new BrowserReadPageTool(browserCopilotService));
            tools.Add(new BrowserPlanFormFillTool(browserCopilotService));
            tools.Add(new BrowserExecuteFormFillTool(browserCopilotService));
            tools.Add(new BrowserNavigateTool(browserCopilotService));
            tools.Add(new BrowserClickTool(browserCopilotService));
            tools.Add(new BrowserNavigateBackTool(browserCopilotService));
            tools.Add(new BrowserTabsTool(browserCopilotService));
            tools.Add(new BrowserDownloadFileTool(browserCopilotService));
        }

        if (osCopilotService is not null)
        {
            tools.Add(new OsMediaStatusTool(osCopilotService));
            tools.Add(new OsMediaControlTool(osCopilotService));
            tools.Add(new OsListWindowsTool(osCopilotService));
            tools.Add(new OsOpenAppTool(osCopilotService));
            tools.Add(new OsCloseCameraTool(osCopilotService));
            tools.Add(new OsWindowActionTool(osCopilotService));
            tools.Add(new OsOpenFileTool(osCopilotService));
            tools.Add(new OsSearchAndOpenFileTool(osCopilotService));
            if (fileOperationsService is not null)
            {
                tools.Add(new OsFileWriteTextTool(osCopilotService, fileOperationsService));
            }
        }

        if (maintenanceService is not null)
        {
            tools.Add(new AnalyzeDiskUsageTool(maintenanceService));
            tools.Add(new PcHealthCheckTool(maintenanceService));
            tools.Add(new ScanCleanableFilesTool(maintenanceService));
            tools.Add(new CleanFilesToQuarantineTool(maintenanceService));
        }

        if (delegatedWorkerService is not null)
        {
            tools.Add(new WorkerStatusTool(delegatedWorkerService));
            tools.Add(new WorkerListWorkflowsTool(delegatedWorkerService));
            tools.Add(new WorkerRunWorkflowTool(delegatedWorkerService));
        }

        if (rustDeskService is not null)
        {
            tools.Add(new RustDeskStatusTool(rustDeskService));
            tools.Add(new RustDeskControlTool(rustDeskService));
        }

        if (emailCalendarService is not null)
        {
            tools.Add(new EmailListRecentTool(emailCalendarService));
            tools.Add(new CalendarListUpcomingTool(emailCalendarService));
            tools.Add(new DailyBriefingDataTool(emailCalendarService));
        }

        return new ToolRegistry(tools);
    }
}
