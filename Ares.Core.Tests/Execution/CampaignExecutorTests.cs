using Ares.Core.Analyzing;
using Ares.Core.AresEnvironment;
using Ares.Core.Device.Providers;
using Ares.Core.Device.Repos;
using Ares.Core.Device.State.Logging;
using Ares.Core.Execution;
using Ares.Core.Execution.ControlTokens;
using Ares.Core.Execution.Executors;
using Ares.Core.Execution.Executors.Composers;
using Ares.Core.Execution.Safety;
using Ares.Core.Execution.StopConditions;
using Ares.Core.Notifications;
using Ares.Core.Planning;
using Ares.Core.Settings;
using Ares.Core.Tests.Data;
using Ares.Core.Tests.Data.Analyzer;
using Ares.Core.Tests.Data.Device;
using Ares.Core.Visualization;
using Ares.Datamodel;
using Ares.Datamodel.Device;
using Ares.Datamodel.Extensions;
using Ares.Datamodel.Planning;
using Ares.Datamodel.Templates;
using Ares.Device;
using Google.Protobuf.WellKnownTypes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using System.Reactive.Linq;

namespace Ares.Core.Tests.Execution;

internal class CampaignExecutorTests
{
  private AnalyzerRepo _analyzerRepo;
  private IAnalyzer _replyAnalyzer;
  private AresDeviceRepo _deviceRepo;
  private IAresDeviceProvider _deviceProvider;
  private IExecutionReportStore _executionReportStore;
  private Mock<IPlanningHelper> _planningHelper;
  private Mock<ISystemSettingsManager> _settingsManager;
  private Mock<IExecutionSafetyManager> _safetyManager;
  private Mock<INotifier> _notifier;
  private List<Mock<IAresDevice>> _safeModeDevices;
  private CampaignComposer _campaignComposer;
  private List<IExecutionSummaryHandler> _summaryHandlers;

  [SetUp]
  public void SetUp()
  {
    _notifier = new Mock<INotifier>();
    var notifier = _notifier.Object;
    _analyzerRepo = new AnalyzerRepo();
    _replyAnalyzer = new TestReplyAnalyzer();
    _analyzerRepo.AddAnalyzer(_replyAnalyzer);

    _executionReportStore = new ExecutionReportStore();
    var executionReporter = new ExecutionReporter(_executionReportStore);

    _planningHelper = new Mock<IPlanningHelper>();
    _planningHelper.Setup(helper => helper.ReseedManualPlanner()).Returns(Task.CompletedTask);
    _planningHelper
      .Setup(helper => helper.TryResolveParameters(
        It.IsAny<IEnumerable<PlannerAllocation>>(),
        It.IsAny<RequestMetadata>(),
        It.IsAny<ExperimentTemplate>(),
        It.IsAny<IEnumerable<Datamodel.Analyzing.AnalysisResponse>>(),
        It.IsAny<IEnumerable<ExperimentOverview>>(),
        It.IsAny<int>(),
        It.IsAny<List<PlanStatusCode>>(),
        It.IsAny<CancellationToken>()))
      .ReturnsAsync(true);

    _settingsManager = new Mock<ISystemSettingsManager>();
    _settingsManager.Setup(manager => manager.GetAresGeneralSettings()).ReturnsAsync(new AresGeneralSettingsConfig
    {
      ExperimentRetryLimit = 1,
      RetryCooldown = new Duration()
    });
    _settingsManager.Setup(manager => manager.GetErrorHandlingByStatusCode(It.IsAny<CommandStatusCode>()))
      .ReturnsAsync(ErrorHandling.StopAndCloseout);

    _safetyManager = new Mock<IExecutionSafetyManager>();
    _safetyManager.Setup(manager => manager.EnterSafeMode()).ReturnsAsync(true);

    var deviceProvider = new Mock<IAresDeviceProvider>();
    deviceProvider.Setup(provider => provider.GetAllDevices()).Returns(() => _safeModeDevices.Select(device => device.Object).ToList());
    _deviceProvider = deviceProvider.Object;
    _safeModeDevices = [];
    _summaryHandlers = [];

    var dbOptions = new DbContextOptionsBuilder<CoreDatabaseContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
    var dbContextFactory = new Mock<IDbContextFactory<CoreDatabaseContext>>();
    dbContextFactory.Setup(factory => factory.CreateDbContext()).Returns(() => new CoreDatabaseContext(dbOptions));
    var analysisHelper = new AnalysisHelper(_analyzerRepo, Mock.Of<ILogger<AnalysisHelper>>(), dbContextFactory.Object, notifier);

    _deviceRepo = new AresDeviceRepo();
    _deviceRepo.AddOrUpdate(new ResultSequenceDevice([]));
    var commandDisplayNameResolver = new Mock<ICommandDisplayNameResolver>();
    commandDisplayNameResolver.Setup(value => value.Resolve(It.IsAny<CommandTemplate>())).Returns("Test command");
    var stepComposer = new StepComposer(_deviceRepo, notifier, _settingsManager.Object, commandDisplayNameResolver.Object);
    var experimentComposer = new ExperimentComposer(stepComposer, _analyzerRepo);

    var campaignLogger = new Mock<ILogger<CampaignExecutor>>();
    var loggerFactory = new Mock<ILoggerFactory>();
    loggerFactory.Setup(factory => factory.CreateLogger(typeof(CampaignExecutor).FullName))
      .Returns(campaignLogger.Object);

    var stateLoggerManager = new StateLoggerManager(
      new DeviceStateLoggerRepository(),
      Mock.Of<IDeviceStateLoggerFactory>(),
      Mock.Of<ILogger<StateLoggerManager>>(),
      dbContextFactory.Object,
      Mock.Of<IAresDeviceProvider>());

    var visualizationService = new Mock<IExperimentVisualizationService>();
    visualizationService
      .Setup(service => service.GenerateVisualizations(
        It.IsAny<ExperimentTemplate>(),
        It.IsAny<IEnumerable<ExperimentExecutionSummary>>(),
        It.IsAny<ExperimentExecutionSummary>(),
        It.IsAny<CancellationToken>()))
      .Returns(Task.CompletedTask);

    _campaignComposer = new CampaignComposer(
      analysisHelper,
      experimentComposer,
      _planningHelper.Object,
      executionReporter,
      _summaryHandlers,
      [],
      [],
      _analyzerRepo,
      notifier,
      loggerFactory.Object,
      Mock.Of<AresVariableManager>(),
      stateLoggerManager,
      _settingsManager.Object,
      _deviceProvider,
      visualizationService.Object);
  }

  [TearDown]
  public void TearDown()
    => _deviceRepo.Dispose();
  

  [Test]
  public async Task Successful_Campaign_Reports_Succeeded_Without_Internal_Execution_States()
  {
    var executor = CreateExecutor();
    var states = ObserveCampaignStates();

    var summary = await executor.Execute(new ExecutionControlTokenSource().Token);

    Assert.Multiple(() =>
    {
      Assert.That(executor.Status.State, Is.EqualTo(ExecutionState.Succeeded));
      Assert.That(summary.ExperimentSummaries, Has.Count.EqualTo(1));
      Assert.That(states, Does.Not.Contain(ExecutionState.InitializeExperiment));
      Assert.That(states, Does.Not.Contain(ExecutionState.Planning));
      Assert.That(states, Does.Not.Contain(ExecutionState.GenerateExecutor));
      Assert.That(states, Does.Not.Contain(ExecutionState.Analyzing));
    });
  }

  [Test]
  public async Task Empty_Experiment_Fails_Without_Analysis()
  {
    var emptyExperiment = TestCampaignProvider.GetExperimentTemplate(_replyAnalyzer, "Empty Experiment", "");
    var executor = CreateExecutor(TestCampaignProvider.GetCampaignTemplate("Empty Campaign", emptyExperiment), addStopCondition: false);

    var summary = await executor.Execute(new ExecutionControlTokenSource().Token);

    Assert.Multiple(() =>
    {
      Assert.That(executor.Status.State, Is.EqualTo(ExecutionState.Failed));
      Assert.That(summary.ExperimentSummaries, Is.Empty);
      Assert.That(_executionReportStore.CampaignExecutionStatus?.AnalysisState, Is.Not.EqualTo(AnalysisState.AnalysisInProgress));
    });
  }

  [Test]
  public async Task Failed_Experiment_Retries_And_Can_Succeed()
  {
    UseDeviceResults(FailedResult(), SuccessfulResults(4));
    ConfigureErrorHandling(ErrorHandling.RetryExperiment);
    var executor = CreateExecutor();
    var states = ObserveCampaignStates();

    var summary = await executor.Execute(new ExecutionControlTokenSource().Token);

    Assert.Multiple(() =>
    {
      Assert.That(executor.Status.State, Is.EqualTo(ExecutionState.Succeeded));
      Assert.That(summary.ExperimentSummaries, Has.Count.EqualTo(1));
      Assert.That(states, Does.Contain(ExecutionState.Retrying));
    });
  }

  [Test]
  public async Task Retry_Count_Resets_For_Each_New_Experiment()
  {
    UseDeviceResults(
      FailedResult(),
      SuccessfulResults(4),
      FailedResult(),
      SuccessfulResults(4));
    ConfigureErrorHandling(ErrorHandling.RetryExperiment);
    var executor = CreateExecutor(stopAfterExperiments: 2);

    var summary = await executor.Execute(new ExecutionControlTokenSource().Token);

    Assert.Multiple(() =>
    {
      Assert.That(executor.Status.State, Is.EqualTo(ExecutionState.Succeeded));
      Assert.That(summary.ExperimentSummaries, Has.Count.EqualTo(2));
    });
  }

  [Test]
  public async Task Replan_Composes_And_Executes_Experiment_Again()
  {
    UseDeviceResults(FailedResult(), SuccessfulResults(4));
    ConfigureErrorHandling(ErrorHandling.Replan);
    var executor = CreateExecutor();
    var states = ObserveCampaignStates();

    await executor.Execute(new ExecutionControlTokenSource().Token);

    Assert.Multiple(() =>
    {
      Assert.That(executor.Status.State, Is.EqualTo(ExecutionState.Succeeded));
      Assert.That(states, Does.Contain(ExecutionState.Replanning));
    });
    _planningHelper.Verify(helper => helper.TryResolveParameters(
      It.IsAny<IEnumerable<PlannerAllocation>>(),
      It.IsAny<RequestMetadata>(),
      It.IsAny<ExperimentTemplate>(),
      It.IsAny<IEnumerable<Datamodel.Analyzing.AnalysisResponse>>(),
      It.IsAny<IEnumerable<ExperimentOverview>>(),
      It.IsAny<int>(),
      It.IsAny<List<PlanStatusCode>>(),
      It.IsAny<CancellationToken>()), Times.Once);
  }

  [Test]
  public async Task Prompted_Error_Reports_Waiting_And_Follows_Decision()
  {
    UseDeviceResults(FailedResult(), SuccessfulResults(4));
    ConfigureErrorHandling(ErrorHandling.PromptUser);
    var executor = CreateExecutor();
    var waitingForDecision = ObserveState(ExecutionState.WaitingForUserDecision);
    var states = ObserveCampaignStates();

    var execution = executor.Execute(new ExecutionControlTokenSource().Token);
    await waitingForDecision.Task.WaitAsync(TimeSpan.FromSeconds(5));
    executor.SubmitUserDecision(ErrorHandling.RetryExperiment);
    await execution;

    Assert.Multiple(() =>
    {
      Assert.That(executor.Status.State, Is.EqualTo(ExecutionState.Succeeded));
      Assert.That(states, Does.Contain(ExecutionState.WaitingForUserDecision));
      Assert.That(states, Does.Contain(ExecutionState.Retrying));
    });
  }

  [Test]
  public async Task Stop_While_Waiting_For_Decision_Completes_And_Reports_Failed()
  {
    UseDeviceResults(FailedResult());
    ConfigureErrorHandling(ErrorHandling.PromptUser);
    var executor = CreateExecutor(addStopCondition: false);
    var controlTokenSource = new ExecutionControlTokenSource();
    var waitingForDecision = ObserveState(ExecutionState.WaitingForUserDecision);

    var execution = executor.Execute(controlTokenSource.Token);
    await waitingForDecision.Task.WaitAsync(TimeSpan.FromSeconds(5));
    controlTokenSource.Cancel();
    var summary = await execution.WaitAsync(TimeSpan.FromSeconds(5));

    Assert.Multiple(() =>
    {
      Assert.That(executor.Status.State, Is.EqualTo(ExecutionState.Failed));
      Assert.That(summary.CloseoutExecutionSummary, Is.Not.Null);
    });
  }

  [Test]
  public async Task Stop_During_Retry_Cooldown_Completes_And_Reports_Failed()
  {
    UseDeviceResults(FailedResult());
    ConfigureErrorHandling(ErrorHandling.RetryExperiment);
    _settingsManager.Setup(manager => manager.GetAresGeneralSettings()).ReturnsAsync(new AresGeneralSettingsConfig
    {
      ExperimentRetryLimit = 1,
      RetryCooldown = Duration.FromTimeSpan(TimeSpan.FromMinutes(1))
    });
    var executor = CreateExecutor(addStopCondition: false);
    var controlTokenSource = new ExecutionControlTokenSource();
    var retrying = ObserveState(ExecutionState.Retrying);

    var execution = executor.Execute(controlTokenSource.Token);
    await retrying.Task.WaitAsync(TimeSpan.FromSeconds(5));
    controlTokenSource.Cancel();
    var summary = await execution.WaitAsync(TimeSpan.FromSeconds(5));

    Assert.Multiple(() =>
    {
      Assert.That(executor.Status.State, Is.EqualTo(ExecutionState.Failed));
      Assert.That(summary.CloseoutExecutionSummary, Is.Not.Null);
    });
  }

  [Test]
  public async Task Successful_Closeout_Does_Not_Enter_Safe_Mode()
  {
    var device = AddSafeModeDevice("Furnace");
    var executor = CreateExecutor(CreateCampaignWithCloseout());

    await executor.Execute(new ExecutionControlTokenSource().Token);

    Assert.That(executor.Status.State, Is.EqualTo(ExecutionState.Succeeded));
    device.Verify(value => value.EnterSafeMode(It.IsAny<CancellationToken>()), Times.Never);
  }

  [Test]
  public async Task Failed_Closeout_Command_Fails_Campaign_And_Enters_Safe_Mode()
  {
    var template = CreateCampaignWithCloseout();
    UseDeviceResults(SuccessfulResults(CountCommands(template.ExperimentTemplate)), FailedResult());
    var device = AddSafeModeDevice("Furnace");
    var executor = CreateExecutor(template);

    var summary = await executor.Execute(new ExecutionControlTokenSource().Token);

    Assert.Multiple(() =>
    {
      Assert.That(executor.Status.State, Is.EqualTo(ExecutionState.Failed));
      Assert.That(summary.ExperimentSummaries, Has.Count.EqualTo(1));
      Assert.That(summary.CloseoutExecutionSummary.StepSummaries.SelectMany(step => step.CommandSummaries).Any(command => !command.Result.Success));
    });
    device.Verify(value => value.EnterSafeMode(It.IsAny<CancellationToken>()), Times.Once);
  }

  [Test]
  public async Task Closeout_That_Cannot_Be_Composed_Fails_Campaign_And_Enters_Safe_Mode()
  {
    var template = CreateCampaignWithCloseout();
    template.CloseoutTemplate.StepTemplates[0].CommandTemplates[0].DeviceCommand.Metadata.DeviceId = "missing-device";
    var device = AddSafeModeDevice("Furnace");
    var executor = CreateExecutor(template);

    await executor.Execute(new ExecutionControlTokenSource().Token);

    Assert.That(executor.Status.State, Is.EqualTo(ExecutionState.Failed));
    device.Verify(value => value.EnterSafeMode(It.IsAny<CancellationToken>()), Times.Once);
  }

  [Test]
  public async Task Unreachable_Device_Does_Not_Keep_Others_From_Entering_Safe_Mode()
  {
    var template = CreateCampaignWithCloseout();
    UseDeviceResults(SuccessfulResults(CountCommands(template.ExperimentTemplate)), FailedResult());
    var unreachable = AddSafeModeDevice("Offline Valve");
    unreachable.Setup(value => value.EnterSafeMode(It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("offline"));
    var reachable = AddSafeModeDevice("Furnace");
    var executor = CreateExecutor(template);

    await executor.Execute(new ExecutionControlTokenSource().Token);

    Assert.That(executor.Status.State, Is.EqualTo(ExecutionState.Failed));
    reachable.Verify(value => value.EnterSafeMode(It.IsAny<CancellationToken>()), Times.Once);
    _notifier.Verify(value => value.Notify("Safe Mode Failed!", It.Is<string>(message => message.Contains("Offline Valve")), NotificationSeverityEnum.Error), Times.Once);
  }

  [Test]
  public async Task Device_That_Never_Answers_Does_Not_Keep_Failed_Campaign_Running()
  {
    var template = CreateCampaignWithCloseout();
    UseDeviceResults(SuccessfulResults(CountCommands(template.ExperimentTemplate)), FailedResult());
    var silent = AddSafeModeDevice("Silent Valve");
    silent.Setup(value => value.EnterSafeMode(It.IsAny<CancellationToken>())).Returns(new TaskCompletionSource().Task);
    var executor = CreateExecutor(template);

    await executor.Execute(new ExecutionControlTokenSource().Token).WaitAsync(TimeSpan.FromSeconds(30));

    Assert.That(executor.Status.State, Is.EqualTo(ExecutionState.Failed));
    _notifier.Verify(value => value.Notify("Safe Mode Failed!", It.Is<string>(message => message.Contains("Silent Valve")), NotificationSeverityEnum.Error), Times.Once);
  }

  [Test]
  public async Task Failing_Notification_Does_Not_Keep_Devices_From_Entering_Safe_Mode()
  {
    var template = CreateCampaignWithCloseout();
    UseDeviceResults(SuccessfulResults(CountCommands(template.ExperimentTemplate)), FailedResult());
    _notifier.Setup(value => value.Notify("Closeout Script Failed!", It.IsAny<string>(), It.IsAny<NotificationSeverityEnum>()))
      .ThrowsAsync(new InvalidOperationException("notification service offline"));
    var device = AddSafeModeDevice("Furnace");
    var executor = CreateExecutor(template);

    await executor.Execute(new ExecutionControlTokenSource().Token);

    Assert.That(executor.Status.State, Is.EqualTo(ExecutionState.Failed));
    device.Verify(value => value.EnterSafeMode(It.IsAny<CancellationToken>()), Times.Once);
  }

  [Test]
  public async Task Stopped_Campaign_Still_Runs_Closeout_Commands()
  {
    var (summary, state) = await StopWhileWaitingForDecision(source => source.Cancel());

    Assert.Multiple(() =>
    {
      Assert.That(state, Is.EqualTo(ExecutionState.Failed));
      Assert.That(summary.CloseoutExecutionSummary.StepSummaries.SelectMany(step => step.CommandSummaries).Count(command => command.Result.Success), Is.EqualTo(1));
    });
  }

  [Test]
  public async Task Campaign_Stopped_While_Paused_Still_Runs_Closeout_Commands()
  {
    var (summary, _) = await StopWhileWaitingForDecision(source =>
    {
      source.Pause();
      source.Cancel();
    });

    Assert.That(summary.CloseoutExecutionSummary.StepSummaries, Has.Count.EqualTo(1));
  }

  [Test]
  public async Task Emergency_Stop_During_Closeout_Fails_Campaign()
  {
    var device = AddSafeModeDevice("Furnace");
    var (executor, execution, source) = await PauseBeforeCloseout();

    source.Abort();
    var summary = await execution.WaitAsync(TimeSpan.FromSeconds(5));

    // The emergency stop itself puts the devices in safe mode
    device.Verify(value => value.EnterSafeMode(It.IsAny<CancellationToken>()), Times.Never);

    Assert.Multiple(() =>
    {
      Assert.That(executor.Status.State, Is.EqualTo(ExecutionState.Failed));
      Assert.That(summary.CloseoutExecutionSummary.StepSummaries.SelectMany(step => step.CommandSummaries).Any(command => command.Result is { Success: true }), Is.False);
    });
  }

  [Test]
  public async Task Emergency_Stop_While_Closeout_Results_Are_Saved_Fails_Campaign()
  {
    var source = new ExecutionControlTokenSource();
    var savedSummaries = 0;
    var handler = new Mock<IExecutionSummaryHandler>();
    handler.Setup(value => value.Handle(It.IsAny<ExperimentExecutionSummary>()))
      .Callback(() =>
      {
        // The experiment is saved first, the closeout second
        if(++savedSummaries == 2)
          source.Abort();
      })
      .Returns(Task.CompletedTask);
    _summaryHandlers.Add(handler.Object);
    var executor = CreateExecutor(CreateCampaignWithCloseout());

    await executor.Execute(source.Token);

    Assert.Multiple(() =>
    {
      Assert.That(savedSummaries, Is.EqualTo(2));
      Assert.That(executor.Status.State, Is.EqualTo(ExecutionState.Failed));
    });
  }

  [Test]
  public async Task Stop_Resumes_A_Paused_Closeout()
  {
    var (executor, execution, source) = await PauseBeforeCloseout();

    source.Cancel();
    var summary = await execution.WaitAsync(TimeSpan.FromSeconds(5));

    Assert.Multiple(() =>
    {
      Assert.That(executor.Status.State, Is.EqualTo(ExecutionState.Succeeded));
      Assert.That(summary.CloseoutExecutionSummary.StepSummaries, Has.Count.EqualTo(1));
    });
  }

  /// <summary>
  /// Runs a campaign and pauses it right before the first closeout command.
  /// </summary>
  private async Task<(ICampaignExecutor Executor, Task<CampaignExecutionSummary> Execution, ExecutionControlTokenSource Source)> PauseBeforeCloseout()
  {
    var executor = CreateExecutor(CreateCampaignWithCloseout());
    var source = new ExecutionControlTokenSource();
    var pausedInCloseout = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var pauseRequested = false;
    _executionReportStore.CampaignStatusObservable.Subscribe(status =>
    {
      if(status is null || !status.ExperimentExecutionStatuses.Any(experiment => experiment.IsCloseout))
        return;

      if(!pauseRequested)
      {
        pauseRequested = true;
        source.Pause();
      }

      if(status.State == ExecutionState.Paused)
        pausedInCloseout.TrySetResult();
    });

    var execution = executor.Execute(source.Token);
    await pausedInCloseout.Task.WaitAsync(TimeSpan.FromSeconds(5));
    return (executor, execution, source);
  }

  [Test]
  public async Task Emergency_Stop_Does_Not_Run_Closeout_Commands()
  {
    var handler = new Mock<IExecutionSummaryHandler>();
    _summaryHandlers.Add(handler.Object);
    var (summary, state) = await StopWhileWaitingForDecision(source => source.Abort());

    Assert.Multiple(() =>
    {
      Assert.That(state, Is.EqualTo(ExecutionState.Failed));
      Assert.That(summary.CloseoutExecutionSummary.StepSummaries, Is.Empty);
    });

    // The closeout is skipped completely, so there is no closeout result to save
    handler.Verify(value => value.Handle(It.IsAny<ExperimentExecutionSummary>()), Times.Never);
  }

  [TestCase(ErrorHandling.EnterSafeMode)]
  [TestCase(ErrorHandling.PromptUser)]
  public async Task Safe_Mode_After_Device_Error_Does_Not_Run_Closeout(ErrorHandling configuredHandling)
  {
    UseDeviceResults(FailedResult());
    ConfigureErrorHandling(configuredHandling);
    var handler = new Mock<IExecutionSummaryHandler>();
    _summaryHandlers.Add(handler.Object);
    var device = AddSafeModeDevice("Furnace");
    var executor = CreateExecutor(CreateCampaignWithCloseout(), addStopCondition: false);
    var waitingForDecision = ObserveState(ExecutionState.WaitingForUserDecision);

    var execution = executor.Execute(new ExecutionControlTokenSource().Token);
    if(configuredHandling == ErrorHandling.PromptUser)
    {
      await waitingForDecision.Task.WaitAsync(TimeSpan.FromSeconds(5));
      executor.SubmitUserDecision(ErrorHandling.EnterSafeMode);
    }

    var summary = await execution.WaitAsync(TimeSpan.FromSeconds(5));

    Assert.Multiple(() =>
    {
      Assert.That(executor.Status.State, Is.EqualTo(ExecutionState.Failed));
      Assert.That(summary.CloseoutExecutionSummary.StepSummaries, Is.Empty);
    });
    device.Verify(value => value.EnterSafeMode(It.IsAny<CancellationToken>()), Times.Once);
    handler.Verify(value => value.Handle(It.IsAny<ExperimentExecutionSummary>()), Times.Never);
  }

  [Test]
  public async Task Decision_Made_As_Soon_As_Prompt_Shows_Is_Accepted()
  {
    UseDeviceResults(FailedResult());
    ConfigureErrorHandling(ErrorHandling.PromptUser);
    var device = AddSafeModeDevice("Furnace");
    var executor = CreateExecutor(CreateCampaignWithCloseout(), addStopCondition: false);
    _executionReportStore.CampaignStatusObservable
      .Where(status => status?.State == ExecutionState.WaitingForUserDecision)
      .Take(1)
      .Subscribe(_ => executor.SubmitUserDecision(ErrorHandling.EnterSafeMode));

    await executor.Execute(new ExecutionControlTokenSource().Token).WaitAsync(TimeSpan.FromSeconds(5));

    device.Verify(value => value.EnterSafeMode(It.IsAny<CancellationToken>()), Times.Once);
  }

  [Test]
  public async Task Safe_Mode_After_Device_Error_Reaches_Other_Devices_When_One_Fails()
  {
    UseDeviceResults(FailedResult());
    ConfigureErrorHandling(ErrorHandling.EnterSafeMode);
    var unreachable = AddSafeModeDevice("Offline Valve");
    unreachable.Setup(value => value.EnterSafeMode(It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("offline"));
    var reachable = AddSafeModeDevice("Furnace");
    var executor = CreateExecutor(CreateCampaignWithCloseout(), addStopCondition: false);

    await executor.Execute(new ExecutionControlTokenSource().Token).WaitAsync(TimeSpan.FromSeconds(5));

    Assert.That(executor.Status.State, Is.EqualTo(ExecutionState.Failed));
    reachable.Verify(value => value.EnterSafeMode(It.IsAny<CancellationToken>()), Times.Once);
    _notifier.Verify(value => value.Notify("Safe Mode Failed!", It.Is<string>(message => message.Contains("Offline Valve")), NotificationSeverityEnum.Error), Times.Once);
  }

  [Test]
  public async Task Startup_Output_Can_Bind_An_Argument_In_Every_Experiment()
  {
    var template = TestCampaignProvider.GetSampleCampaignTemplate(_replyAnalyzer);
    var experimentCommand = template.ExperimentTemplate.StepTemplates[0].CommandTemplates[0];
    var startupCommand = experimentCommand.Clone();
    startupCommand.DeviceCommand.Metadata.Name = "startup";
    startupCommand.OutputVarName = "startupResult";
    template.StartupTemplate = CreateEmptyTemplate("Startup");
    template.StartupTemplate.StepTemplates.Add(TestCampaignProvider.GetStepTemplate("Startup step", false, startupCommand));

    experimentCommand.DeviceCommand.Metadata.Name = "consumeStartup";
    var binding = experimentCommand.ArgumentBindings[0];
    binding.Metadata.Schema = new AresValueSchema { Type = AresDataType.Number };
    binding.SetCommandVariableSource("startupResult.offset");

    var device = new StartupOutputDevice();
    _deviceRepo.AddOrUpdate(device);
    var executor = CreateExecutor(template, stopAfterExperiments: 2);
    using var control = new ExecutionControlTokenSource();

    var summary = await executor.Execute(control.Token).WaitAsync(TimeSpan.FromSeconds(5));

    using var assertions = Assert.EnterMultipleScope();
    Assert.That(executor.Status.State, Is.EqualTo(ExecutionState.Succeeded));
    Assert.That(summary.ExperimentSummaries, Has.Count.EqualTo(2));
    Assert.That(device.StartupCalls, Is.EqualTo(1));
    Assert.That(device.ReceivedValues, Is.EqualTo(new[] { 42d, 42d }));
  }

  private async Task<(CampaignExecutionSummary Summary, ExecutionState State)> StopWhileWaitingForDecision(Action<ExecutionControlTokenSource> stop)
  {
    UseDeviceResults(FailedResult());
    ConfigureErrorHandling(ErrorHandling.PromptUser);
    var executor = CreateExecutor(CreateCampaignWithCloseout(), addStopCondition: false);
    var controlTokenSource = new ExecutionControlTokenSource();
    var waitingForDecision = ObserveState(ExecutionState.WaitingForUserDecision);

    var execution = executor.Execute(controlTokenSource.Token);
    await waitingForDecision.Task.WaitAsync(TimeSpan.FromSeconds(5));
    stop(controlTokenSource);
    var summary = await execution.WaitAsync(TimeSpan.FromSeconds(5));
    return (summary, executor.Status.State);
  }

  private CampaignTemplate CreateCampaignWithCloseout()
  {
    var template = TestCampaignProvider.GetSampleCampaignTemplate(_replyAnalyzer);
    var command = template.ExperimentTemplate.StepTemplates[0].CommandTemplates[0].Clone();
    command.UniqueId = Guid.NewGuid().ToString();
    command.OutputVarName = "";
    var step = new StepTemplate { UniqueId = Guid.NewGuid().ToString(), Name = "Shut down" };
    step.CommandTemplates.Add(command);
    template.CloseoutTemplate = CreateEmptyTemplate("Closeout");
    template.CloseoutTemplate.StepTemplates.Add(step);
    return template;
  }

  private static int CountCommands(ExperimentTemplate template)
    => template.StepTemplates.Sum(step => step.CommandTemplates.Count);

  private Mock<IAresDevice> AddSafeModeDevice(string name)
  {
    var device = new Mock<IAresDevice>();
    device.SetupGet(value => value.Name).Returns(name);
    device.Setup(value => value.EnterSafeMode(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
    _safeModeDevices.Add(device);
    return device;
  }

  private ICampaignExecutor CreateExecutor(CampaignTemplate template = null, int stopAfterExperiments = 1, bool addStopCondition = true)
  {
    template ??= TestCampaignProvider.GetSampleCampaignTemplate(_replyAnalyzer);
    template.StartupTemplate ??= CreateEmptyTemplate("Startup");
    template.CloseoutTemplate ??= CreateEmptyTemplate("Closeout");
    var commands = template.ExperimentTemplate.StepTemplates.SelectMany(step => step.CommandTemplates).ToArray();
    for(var i = 1; i < commands.Length; i++)
      commands[i].OutputVarName = $"UnusedOutput{i}";

    var executor = _campaignComposer.Compose(template);
    if(addStopCondition)
      executor.StopConditions.Add(new NumExperimentsRun(_executionReportStore, (uint)stopAfterExperiments));

    return executor;
  }

  private ExperimentTemplate CreateEmptyTemplate(string name)
    => new()
    {
      AnalyzerId = _replyAnalyzer.UniqueId,
      Name = name,
      Resolved = true,
      UniqueId = Guid.NewGuid().ToString()
    };

  private List<ExecutionState> ObserveCampaignStates()
  {
    var states = new List<ExecutionState>();
    _executionReportStore.CampaignStatusObservable
      .Where(status => status is not null)
      .Select(status => status!.State)
      .Subscribe(states.Add);
    return states;
  }

  private TaskCompletionSource ObserveState(ExecutionState expectedState)
  {
    var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    _executionReportStore.CampaignStatusObservable
      .Where(status => status?.State == expectedState)
      .Take(1)
      .Subscribe(_ => source.TrySetResult());
    return source;
  }

  private void ConfigureErrorHandling(ErrorHandling handling)
  {
    _settingsManager.Setup(manager => manager.GetErrorHandlingByStatusCode(It.IsAny<CommandStatusCode>()))
      .ReturnsAsync(handling);
  }

  private void UseDeviceResults(params CommandResult[][] resultGroups)
    => _deviceRepo.AddOrUpdate(new ResultSequenceDevice(resultGroups.SelectMany(results => results)));

  private static CommandResult[] SuccessfulResults(int count)
    => Enumerable.Range(0, count).Select(_ => SuccessfulResult()).ToArray();

  private static CommandResult SuccessfulResult()
    => new() { Success = true, Result = AresValueHelper.CreateNumber(1) };

  private static CommandResult[] FailedResult()
    => [new CommandResult { Success = false, StatusCode = CommandStatusCode.CommandFailed, Error = "Test failure" }];

  private sealed class StartupOutputDevice : TestDevice
  {
    public int StartupCalls { get; private set; }
    public List<double> ReceivedValues { get; } = [];

    public override Task<CommandResult> ExecuteCommand(string command, List<DeviceCommandArgument> parameters, CancellationToken token)
    {
      if(command == "startup")
      {
        StartupCalls++;
        var value = AresValueHelper.CreateStruct();
        value.StructValue.Fields["offset"] = AresValueHelper.CreateNumber(42);
        return Task.FromResult(new CommandResult { Success = true, Result = value });
      }

      if(command == "consumeStartup")
        ReceivedValues.Add(parameters.Single().ArgValue.NumberValue);

      return Task.FromResult(SuccessfulResult());
    }
  }

  private sealed class ResultSequenceDevice : TestDevice
  {
    private readonly Queue<CommandResult> _results;

    public ResultSequenceDevice(IEnumerable<CommandResult> results)
      =>  _results = new Queue<CommandResult>(results);
   
    public override Task<CommandResult> ExecuteCommand(string command, List<DeviceCommandArgument> parameters, CancellationToken token)
    {
      if(token.IsCancellationRequested)
        return Task.FromResult(new CommandResult { Success = false });

      return Task.FromResult(_results.Count > 0 ? _results.Dequeue() : SuccessfulResult());
    }
  }
}
