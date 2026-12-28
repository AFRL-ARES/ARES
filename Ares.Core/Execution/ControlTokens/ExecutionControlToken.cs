namespace Ares.Core.Execution.ControlTokens;

public readonly struct ExecutionControlToken
{
  private readonly ExecutionControlTokenSource _tokenSource;

  public ExecutionControlToken(ExecutionControlTokenSource tokenSource)
  {
    _tokenSource = tokenSource;
  }

  public bool IsPaused => _tokenSource.PauseToken.IsPaused;

  public bool IsCancelled => _tokenSource.CancellationToken.IsCancellationRequested;

  public CancellationToken CancellationToken => _tokenSource.CancellationToken;

  public PauseToken PauseToken => _tokenSource.PauseToken;

  public void WaitForResume()
  {
    _tokenSource.WaitForResume();
  }

  public Task WaitForResumeAsync()
  {
    return _tokenSource.WaitForResumeAsync();
  }

  public void Pause()
  {
    _tokenSource.Pause();
  }

  /// <summary>
  /// Stops everything, including the closeout script.
  /// </summary>
  public void Abort()
  {
    _tokenSource.Abort();
  }

  public ExecutionControlTokenSource CreateCloseoutTokenSource()
    => _tokenSource.CreateCloseoutTokenSource();
}
