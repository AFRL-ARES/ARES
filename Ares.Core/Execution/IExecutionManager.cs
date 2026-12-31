using Ares.Core.Execution.StopConditions;
using Ares.Datamodel;

namespace Ares.Core.Execution;

public interface IExecutionManager
{
  /// <summary>
  /// A list of stop conditions for the current campaign (null if no campaign is loaded)
  /// </summary>
  public IList<IStopCondition> CampaignStopConditions { get; }

  /// <summary>
  /// A int value that determines how often a campaign will re-plan it's experiment, defaults to one
  /// </summary>
  public int ReplicateRate { get; }

  /// <summary>
  /// An int value that determines how many experiments are planned for per planning request
  /// </summary>
  public int PlanningBatchSize { get; }

  /// <summary>
  /// A boolean value that determines whether a campaign stops when all the analyzer objectives are achieved or just one
  /// </summary>
  public bool AchieveAllStopConditions { get; }

  /// <summary>
  /// Indicates whether the currently loaded campaign has all the prerequisites in order to start and run
  /// </summary>
  public Task<bool> CanRun();

  /// <summary>
  /// Starts the campaign if not already running.
  /// Throws an <see cref="InvalidOperationException" /> if the campaign template has not been set or the execution
  /// prerequisite have not been met
  /// </summary>
  /// <param name="executionNotes"> User notes written for an execution instance, not specific to a template.</param>
  /// <returns>A task that will complete when the campaign completes</returns>
  Task Start(string executionNotes, List<AresCampaignTag> campaignTags);

  /// <summary>
  /// Stops the campaign execution if running or paused. Does nothing if the campaign is not running.
  /// Does not guarantee that the currently running command will immediately stop as that depends on its stopping
  /// implementation
  /// </summary>
  void Stop();

  /// <summary>
  /// Stops the campaign right away without running its closeout script
  /// </summary>
  void EmergencyStop();

  /// <summary>
  /// Pauses the campaign execution.
  /// Does not guarantee that the currently running command will immediately pause as that depends on its pausing
  /// implementation
  /// </summary>
  void Pause();

  /// <summary>
  /// Resumes the campaign execution if paused, does nothing otherwise.
  /// </summary>
  void Resume();

  /// <summary>
  /// Updates the replication rate of the campaign
  /// </summary>
  /// <param name="newRate"></param>
  void UpdateReplicateRate(int newRate);

  /// <summary>
  /// Updates the batch planning size
  /// </summary>
  /// <param name="batchSize"></param>
  void UpdateBatchPlanningSize(int batchSize);

  /// <summary>
  /// A method to update the boolean value determining how analysis objectives are achieved
  /// </summary>
  /// <param name="achieveAllObjectives"></param>
  void UpdateAchieveAllObjectivesValue(bool achieveAllObjectives);

  /// Submits a user decision for how to handle an error that has occurred during execution
  /// </summary>
  /// <param name="decision"></param>
  void SubmitUserDecision(ErrorHandling decision);

  /// <summary>
  /// Checks whether the prerequisites to execution have been met
  /// </summary>
  /// <returns> An error string if the campaign is not executable, an empty string otherwise </returns>
  Task<string> CheckCampaignStartPrerequisites();

  /// <summary>
  /// The time the most recent execution was started.
  /// </summary>
  DateTime? ExecutionStartTime { get; set; }
}
