namespace OpenWorker.Gameplay.Ai;

/// <summary>
/// A common action: the monster plays it and goes on when it is over.
/// </summary>
public sealed partial class AiMachine
{
    private void StartCommonAction(int index)
    {
        var name = _profile.CommonActions[index];

        _actionEnd = 0f;

        if (string.IsNullOrEmpty(name) || name == "0")
        {
            return;
        }

        _host.StopMoving(true);

        _actionEnd = _host.PlayAction(name);
    }

    private void UpdateCommonAction()
    {
        if (_stateTime >= _actionEnd)
        {
            ChangeState(_host.IsBattlePose ? AiState.SelectAction : AiState.Wait);
        }
    }
}
