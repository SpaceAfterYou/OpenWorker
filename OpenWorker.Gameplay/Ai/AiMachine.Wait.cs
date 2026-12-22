namespace OpenWorker.Gameplay.Ai;

/// <summary>
/// A monster that waits: it looks around every so often for somebody to fight.
/// </summary>
public sealed partial class AiMachine
{
    private void StartWait()
    {
        ClearTarget();

        _searchTime = 0f;
        _lastSkillTime = -1f;

        if (_host.IsBattlePose)
        {
            _host.SetBattlePose(false, true);
        }

        // Somebody who stands where he is looks around at once, the others only after a moment.
        if (_host.IsStatic)
        {
            _searchTime = _profile.SearchDelay;
        }
    }

    private void UpdateWait(float elapsed)
    {
        if (_profile.SeeksEnemies)
        {
            LookAround(elapsed);
        }
    }

    /// <summary>
    /// Every so often looks for somebody to attack, and goes to fight the one it finds.
    /// </summary>
    private void LookAround(float elapsed)
    {
        // A monster that patrols with its weapon drawn is not drawn to anybody it sees, only to somebody who hits it.
        if (_profile.PatrolMonster)
        {
            return;
        }

        _searchTime += elapsed;

        if (_searchTime <= _profile.SearchDelay)
        {
            return;
        }

        _searchTime = 0f;

        SearchTarget();

        if (_targetId != NoTarget)
        {
            ChangeState(AiState.SelectAction);
        }
    }
}
