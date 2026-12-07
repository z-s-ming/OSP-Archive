using System;
using System.Collections.Generic;

public class ProactiveResetIntentDispatcher
{
    private readonly IProactiveResetCooldownPolicy cooldownPolicy;

    public ProactiveResetIntentDispatcher(IProactiveResetCooldownPolicy cooldownPolicy)
    {
        this.cooldownPolicy = cooldownPolicy;
    }

    public void Dispatch(List<ProactiveResetIntent> intents, RedirectedUnit[] units, int frameIndex)
    {
        if (intents == null || intents.Count == 0 || units == null)
            return;

        for (int i = 0; i < intents.Count; i++)
        {
            ProactiveResetIntent intent = intents[i];
            if (!TryResolveDispatchableIntent(intent, units, frameIndex, out RedirectedUnit selectedUnit, out RedirectedUnit otherUnit))
                continue;

            selectedUnit.SetProactiveUserResetIntent(
                otherUnit.GetRealUser(),
                intent.ResetDirection,
                intent.IsBidirectionalUserResetEvent,
                intent.SelectedUserId,
                intent.OtherUserId,
                intent.OriginTriggerId,
                intent.OriginCandidateId,
                intent.DecisionId);
        }
    }

    /// <summary>
    /// Applies the same eligibility checks as Dispatch without mutating any user state.
    /// This is used by shadow runs to record which proactive intents would have been
    /// dispatched while leaving the baseline trajectory untouched.
    /// </summary>
    public List<ProactiveResetIntent> CollectDispatchableIntents(
        List<ProactiveResetIntent> intents,
        RedirectedUnit[] units,
        int frameIndex)
    {
        List<ProactiveResetIntent> dispatchable = new List<ProactiveResetIntent>();
        if (intents == null || intents.Count == 0 || units == null)
            return dispatchable;

        for (int i = 0; i < intents.Count; i++)
        {
            ProactiveResetIntent intent = intents[i];
            if (TryResolveDispatchableIntent(intent, units, frameIndex, out _, out _))
                dispatchable.Add(intent);
        }

        return dispatchable;
    }

    private bool TryResolveDispatchableIntent(
        ProactiveResetIntent intent,
        RedirectedUnit[] units,
        int frameIndex,
        out RedirectedUnit selectedUnit,
        out RedirectedUnit otherUnit)
    {
        selectedUnit = null;
        otherUnit = null;
        if (units == null || intent.SelectedUserId < 0 || intent.SelectedUserId >= units.Length)
            return false;
        if (intent.OtherUserId < 0 || intent.OtherUserId >= units.Length)
            return false;

        selectedUnit = units[intent.SelectedUserId];
        otherUnit = units[intent.OtherUserId];
        if (selectedUnit == null || selectedUnit.GetRealUser() == null ||
            otherUnit == null || otherUnit.GetRealUser() == null)
        {
            selectedUnit = null;
            otherUnit = null;
            return false;
        }

        if (!string.Equals(selectedUnit.GetStatus(), "IDLE", StringComparison.Ordinal))
        {
            selectedUnit = null;
            otherUnit = null;
            return false;
        }

        if (cooldownPolicy != null && cooldownPolicy.IsCoolingDown(intent.SelectedUserId, frameIndex))
        {
            selectedUnit = null;
            otherUnit = null;
            return false;
        }

        if (cooldownPolicy != null && cooldownPolicy.IsPairCoolingDown(intent.SelectedUserId, intent.OtherUserId, frameIndex))
        {
            selectedUnit = null;
            otherUnit = null;
            return false;
        }

        return true;
    }
}
