namespace OpenWorker.Lua.Managers;

public sealed partial class LuaCreatureManager
{
    /// <summary>
    /// The monsters think on the thread of the world, one after another, so nothing they do can meet another change
    /// halfway. The maze calls it at every step of the clock. A monster that goes during the step is skipped, one that
    /// comes thinks from the next step on.
    /// </summary>
    public void Step(TimeSpan elapsed)
    {
        if (Closed)
        {
            return;
        }

        _stepped += elapsed;

        var seconds = (float)elapsed.TotalSeconds;
        var now = Now;
        var count = Minds.BeginStep();

        // The monsters of a maze that plays a cutscene do nothing until it is over.
        var held = MonstersHeld?.Invoke() == true;

        try
        {
            for (var index = 0; index < count && !Closed && !held; index++)
            {
                if (Minds.At(index) is not { } body)
                {
                    continue;
                }

                try
                {
                    RestoreSuperArmor(body.Entity);

                    // A monster that is stunned, asleep, paralysed or frozen does nothing until it is over; a still one never.
                    if (Still.Contains(body.Entity) || Buffs?.IsHeld(body.Entity) == true)
                    {
                        continue;
                    }

                    body.Update(now, seconds, !Puppets.Contains(body.Entity));
                }

                catch (Exception e)
                {
                    Logger.MonsterFailedToThink(e, body.Behavior.Id);
                }
            }
        }

        finally
        {
            Minds.EndStep();
        }

        TellCrossings();
        StepParts(now);
        Helpers.Step(now, seconds);
    }
}
