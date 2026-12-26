namespace Ares.Core.Execution.ControlTokens;

/// <summary>
/// Combination of a <see cref="PauseTokenSource" /> and a <see cref="CancellationTokenSource" /> so that we would only
/// need to pass in one object throughout the execution stack
/// </summary>
public class ExecutionControlTokenSource : IDisposable
{
  private readonly CancellationTokenSource _cancellationTokenSource;
  private readonly CancellationTokenSource _abortTokenSource = new();
  private readonly PauseTokenSource _pauseTokenSource;
  private readonly bool _ownsPauseTokenSource;

  public ExecutionControlTokenSource()
  {
    _cancellationTokenSource = new CancellationTokenSource();
    _pauseTokenSource = new PauseTokenSource();
    _ownsPauseTokenSource = true;
  }

  private ExecutionControlTokenSource(PauseTokenSource pauseTokenSource, CancellationToken abortToken)
  {
    _cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(abortToken);
    _pauseTokenSource = pauseTokenSource;
  }

  public CancellationToken CancellationToken => _cancellationTokenSource.Token;
  public PauseToken PauseToken => _pauseTokenSource.Token;

  public ExecutionControlToken Token => new(this);

  public void Dispose()
  {
    _cancellationTokenSource.Dispose();
    _abortTokenSource.Dispose();
    if(_ownsPauseTokenSource)
      _pauseTokenSource.Dispose();
  }

  public void Pause()
  {
    _pauseTokenSource.Pause();
  }

  /// <summary>
  /// Stops the experiments. The closeout script still runs.
  /// Also resumes a paused campaign, which would otherwise never get to finish its closeout script.
  /// </summary>
  public void Cancel()
  {
    _cancellationTokenSource.Cancel();
    _pauseTokenSource.Resume();
  }

  /// <summary>
  /// Stops everything, including the closeout script. Meant for an emergency stop.
  /// </summary>
  public void Abort()
  {
    _abortTokenSource.Cancel();
    _cancellationTokenSource.Cancel();
  }

  /// <summary>
  /// Creates the source used while the closeout script runs. <see cref="Cancel" /> doesn't reach it, <see cref="Abort" /> does.
  /// Pausing and resuming is shared with this source.
  /// </summary>
  public ExecutionControlTokenSource CreateCloseoutTokenSource()
    => new(_pauseTokenSource, _abortTokenSource.Token);

  public void Resume()
  {
    _pauseTokenSource.Resume();
  }

  public void WaitForResume()
  {
    _pauseTokenSource.Wait(CancellationToken);
  }

  public Task WaitForResumeAsync()
  {
    return _pauseTokenSource.WaitAsync(CancellationToken);
  }
}