using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

/// <summary>
/// Observes contacts and ordinary user-reset starts while a proactive user reset is active.
/// This logger is read-only: it does not participate in reset detection, arbitration, or execution.
/// </summary>
public static class ProactiveResetPairOutcomeLogger
{
    private const string SUMMARY_FILE_NAME = "proactive_execution_pair_outcome.csv";
    private const string DETAIL_FILE_NAME = "proactive_execution_encounters.csv";
    private const string SUMMARY_HEADER =
        "Date,Timestamp,runId,episodeObjectId,episodeSeed,originTriggerId,originCandidateId,decisionId,executionId," +
        "selectedUserId,originalOtherUserId,pairMinUserId,pairMaxUserId,startFrame,endFrame,startTime,endTime," +
        "durationSeconds,sampledFrameCount,completionStatus,originalPairDistanceAtStart,originalPairCollisionThreshold," +
        "originalPairCollisionAtStart,originalPairEnteredCollisionDuringExecution,originalPairEverCollisionDuringExecution," +
        "originalPairMinDistanceDuringExecution,originalPairMinClearanceDuringExecution," +
        "originalOtherUserStartedOrdinaryResetDuringExecution,originalOtherUserOrdinaryResetCount," +
        "thirdPartyCollisionDuringExecution,thirdPartyCollisionUserIds,thirdPartyOrdinaryResetDuringExecution," +
        "thirdPartyOrdinaryResetCount,thirdPartyOrdinaryResetParticipantIds";
    private const string DETAIL_HEADER =
        "Date,Timestamp,runId,episodeObjectId,episodeSeed,originTriggerId,executionId,selectedUserId,originalOtherUserId," +
        "eventFrame,eventTime,eventType,contactUserId,pairClassification,distance,collisionThreshold,isIntersecting," +
        "ordinaryResetUserId,ordinaryResetOtherUserId,ordinaryResetMode";

    private sealed class ExecutionSession
    {
        public RedirectedUnit SelectedUnit;
        public Object2D OriginalOtherUser;
        public string RunId;
        public int EpisodeObjectId;
        public int EpisodeSeed;
        public int OriginTriggerId;
        public int OriginCandidateId;
        public int DecisionId;
        public int ExecutionId;
        public int SelectedUserId;
        public int OriginalOtherUserId;
        public int StartFrame;
        public float StartTime;
        public int SampledFrameCount;
        public float OriginalPairDistanceAtStart = float.NaN;
        public float OriginalPairCollisionThreshold = float.NaN;
        public float OriginalPairMinDistance = float.PositiveInfinity;
        public bool OriginalPairCollisionAtStart;
        public bool OriginalPairEnteredCollision;
        public bool OriginalPairEverCollision;
        public bool OriginalOtherUserStartedOrdinaryReset;
        public int OriginalOtherUserOrdinaryResetCount;
        public int ThirdPartyOrdinaryResetCount;
        public readonly HashSet<int> ActiveCollisionUserIds = new HashSet<int>();
        public readonly HashSet<int> ThirdPartyCollisionUserIds = new HashSet<int>();
        public readonly HashSet<int> ThirdPartyOrdinaryResetUserIds = new HashSet<int>();
    }

    private static readonly Dictionary<int, ExecutionSession> activeSessionsByExecutionId =
        new Dictionary<int, ExecutionSession>();
    private static string summaryFilePath = string.Empty;
    private static string detailFilePath = string.Empty;

    public static void ResetSession(string completionStatus = "EPISODE_RESET")
    {
        try
        {
            FinishAll(completionStatus);
        }
        catch (Exception e)
        {
            Debug.LogWarning("ProactiveResetPairOutcomeLogger ResetSession ERROR: " + e);
        }
        finally
        {
            activeSessionsByExecutionId.Clear();
            summaryFilePath = string.Empty;
            detailFilePath = string.Empty;
        }
    }

    public static void BeginExecution(
        RedirectedUnit selectedUnit,
        int selectedUserId,
        int originalOtherUserId,
        int originTriggerId,
        int originCandidateId,
        int decisionId,
        int executionId)
    {
        if (!ShouldLoggingBeEnabled() || selectedUnit == null || selectedUserId < 0 || originalOtherUserId < 0)
            return;

        EnsureLogFiles();
        if (string.IsNullOrEmpty(summaryFilePath) || string.IsNullOrEmpty(detailFilePath))
            return;

        if (activeSessionsByExecutionId.TryGetValue(executionId, out ExecutionSession existing))
        {
            FinishSession(existing, "REPLACED_DUPLICATE_EXECUTION_ID");
            activeSessionsByExecutionId.Remove(executionId);
        }

        RedirectedUnit[] units = ResolveUnits();
        RedirectedUnit originalOtherUnit = ResolveUnitByIndex(units, originalOtherUserId);
        ExecutionSession session = new ExecutionSession
        {
            SelectedUnit = selectedUnit,
            OriginalOtherUser = originalOtherUnit != null ? originalOtherUnit.GetRealUser() : null,
            RunId = ResolveRunId(),
            EpisodeObjectId = selectedUnit.controller != null ? selectedUnit.controller.GetEpisodeID() : -1,
            EpisodeSeed = ResolveEpisodeSeed(),
            OriginTriggerId = originTriggerId,
            OriginCandidateId = originCandidateId,
            DecisionId = decisionId,
            ExecutionId = executionId,
            SelectedUserId = selectedUserId,
            OriginalOtherUserId = originalOtherUserId,
            StartFrame = Time.frameCount,
            StartTime = Time.time
        };

        activeSessionsByExecutionId.Add(executionId, session);
        SampleSession(session, ResolveUnits(), true);
    }

    public static void Tick(RedirectedUnit[] units)
    {
        if (activeSessionsByExecutionId.Count == 0)
            return;

        List<int> executionIds = new List<int>(activeSessionsByExecutionId.Keys);
        for (int i = 0; i < executionIds.Count; i++)
        {
            int executionId = executionIds[i];
            if (!activeSessionsByExecutionId.TryGetValue(executionId, out ExecutionSession session))
                continue;

            RedirectedUnit selectedUnit = session.SelectedUnit;
            if (selectedUnit == null || selectedUnit.GetRealUser() == null)
            {
                FinishSession(session, "SELECTED_UNIT_UNAVAILABLE");
                activeSessionsByExecutionId.Remove(executionId);
                continue;
            }

            SampleSession(session, units, false);

            if (!string.Equals(selectedUnit.GetStatus(), "USER_RESET", StringComparison.Ordinal))
            {
                FinishSession(session, "STATUS_ENDED");
                activeSessionsByExecutionId.Remove(executionId);
            }
        }
    }

    public static void NotifyOrdinaryUserResetStarted(
        int resetUserId,
        int otherUserId,
        bool isBidirectionalResetEvent)
    {
        if (activeSessionsByExecutionId.Count == 0 || resetUserId < 0 || otherUserId < 0)
            return;

        List<ExecutionSession> sessions = new List<ExecutionSession>(activeSessionsByExecutionId.Values);
        for (int i = 0; i < sessions.Count; i++)
        {
            ExecutionSession session = sessions[i];
            int contactUserId = -1;
            if (resetUserId == session.SelectedUserId)
                contactUserId = otherUserId;
            else if (otherUserId == session.SelectedUserId)
                contactUserId = resetUserId;

            if (contactUserId < 0)
                continue;

            string pairClassification = contactUserId == session.OriginalOtherUserId
                ? "ORIGINAL_PAIR"
                : "THIRD_PARTY";

            bool contactUserStartedReset = resetUserId == contactUserId && otherUserId == session.SelectedUserId;
            if (contactUserStartedReset && contactUserId == session.OriginalOtherUserId)
            {
                session.OriginalOtherUserStartedOrdinaryReset = true;
                session.OriginalOtherUserOrdinaryResetCount++;
            }
            else if (contactUserStartedReset)
            {
                session.ThirdPartyOrdinaryResetCount++;
                session.ThirdPartyOrdinaryResetUserIds.Add(contactUserId);
            }

            RedirectedUnit[] units = ResolveUnits();
            RedirectedUnit selectedUnit = session.SelectedUnit;
            RedirectedUnit contactUnit = ResolveUnitByIndex(units, contactUserId);
            MeasureContact(selectedUnit, contactUnit, out float distance, out float threshold, out bool isIntersecting);
            AppendDetailRow(
                session,
                "ORDINARY_RESET_START",
                contactUserId,
                pairClassification,
                distance,
                threshold,
                isIntersecting,
                resetUserId,
                otherUserId,
                isBidirectionalResetEvent ? "BIDIRECTIONAL" : "SINGLE");
        }
    }

    public static void NotifyProactiveResetEnded(RedirectedUnit selectedUnit, string completionStatus)
    {
        if (activeSessionsByExecutionId.Count == 0 || selectedUnit == null)
            return;

        List<int> executionIds = new List<int>(activeSessionsByExecutionId.Keys);
        for (int i = 0; i < executionIds.Count; i++)
        {
            int executionId = executionIds[i];
            ExecutionSession session = activeSessionsByExecutionId[executionId];
            if (session.SelectedUnit != selectedUnit)
                continue;

            SampleSession(session, ResolveUnits(), false);
            FinishSession(session, string.IsNullOrEmpty(completionStatus) ? "COMPLETED" : completionStatus);
            activeSessionsByExecutionId.Remove(executionId);
        }
    }

    private static void FinishAll(string completionStatus)
    {
        if (activeSessionsByExecutionId.Count == 0)
            return;

        List<ExecutionSession> sessions = new List<ExecutionSession>(activeSessionsByExecutionId.Values);
        for (int i = 0; i < sessions.Count; i++)
        {
            SampleSession(sessions[i], ResolveUnits(), false);
            FinishSession(sessions[i], completionStatus);
        }
    }

    private static void SampleSession(ExecutionSession session, RedirectedUnit[] units, bool isStartSample)
    {
        if (session == null || units == null)
            return;

        RedirectedUnit selectedUnit = session.SelectedUnit;
        if (selectedUnit == null || selectedUnit.GetRealUser() == null)
            return;

        session.SampledFrameCount++;
        HashSet<int> collisionsThisSample = new HashSet<int>();

        for (int i = 0; i < units.Length; i++)
        {
            RedirectedUnit contactUnit = units[i];
            if (contactUnit == null || contactUnit.GetRealUser() == null || i == session.SelectedUserId)
                continue;

            int contactUserId = i;
            MeasureContact(selectedUnit, contactUnit, out float distance, out float threshold, out bool isIntersecting);
            bool isOriginalPair = session.OriginalOtherUser != null
                ? contactUnit.GetRealUser() == session.OriginalOtherUser
                : contactUserId == session.OriginalOtherUserId;

            if (isOriginalPair)
            {
                if (isStartSample)
                {
                    session.OriginalPairDistanceAtStart = distance;
                    session.OriginalPairCollisionThreshold = threshold;
                    session.OriginalPairCollisionAtStart = isIntersecting;
                }

                if (!float.IsNaN(distance))
                    session.OriginalPairMinDistance = Mathf.Min(session.OriginalPairMinDistance, distance);

                if (isIntersecting)
                {
                    if (!isStartSample && !session.OriginalPairCollisionAtStart && !session.OriginalPairEverCollision)
                        session.OriginalPairEnteredCollision = true;

                    session.OriginalPairEverCollision = true;
                }
            }

            if (!isIntersecting)
                continue;

            collisionsThisSample.Add(contactUserId);
            if (!isOriginalPair)
                session.ThirdPartyCollisionUserIds.Add(contactUserId);

            if (!session.ActiveCollisionUserIds.Contains(contactUserId))
            {
                AppendDetailRow(
                    session,
                    isStartSample ? "COLLISION_AT_START" : "COLLISION_ENTER",
                    contactUserId,
                    isOriginalPair ? "ORIGINAL_PAIR" : "THIRD_PARTY",
                    distance,
                    threshold,
                    true,
                    -1,
                    -1,
                    "NONE");
            }
        }

        session.ActiveCollisionUserIds.Clear();
        foreach (int contactUserId in collisionsThisSample)
            session.ActiveCollisionUserIds.Add(contactUserId);
    }

    private static void FinishSession(ExecutionSession session, string completionStatus)
    {
        if (session == null)
            return;

        EnsureLogFiles();
        if (string.IsNullOrEmpty(summaryFilePath))
            return;

        float endTime = Time.time;
        float minDistance = float.IsPositiveInfinity(session.OriginalPairMinDistance)
            ? float.NaN
            : session.OriginalPairMinDistance;
        float minClearance = float.IsNaN(minDistance) || float.IsNaN(session.OriginalPairCollisionThreshold)
            ? float.NaN
            : minDistance - session.OriginalPairCollisionThreshold;

        StringBuilder sb = new StringBuilder();
        AppendCommonPrefix(sb, session);
        sb.Append(session.OriginCandidateId).Append(',');
        sb.Append(session.DecisionId).Append(',');
        sb.Append(session.ExecutionId).Append(',');
        sb.Append(session.SelectedUserId).Append(',');
        sb.Append(session.OriginalOtherUserId).Append(',');
        sb.Append(Mathf.Min(session.SelectedUserId, session.OriginalOtherUserId)).Append(',');
        sb.Append(Mathf.Max(session.SelectedUserId, session.OriginalOtherUserId)).Append(',');
        sb.Append(session.StartFrame).Append(',');
        sb.Append(Time.frameCount).Append(',');
        sb.Append(ToInvariant(session.StartTime)).Append(',');
        sb.Append(ToInvariant(endTime)).Append(',');
        sb.Append(ToInvariant(Mathf.Max(0.0f, endTime - session.StartTime))).Append(',');
        sb.Append(session.SampledFrameCount).Append(',');
        sb.Append(SanitizeCsv(completionStatus)).Append(',');
        sb.Append(ToInvariant(session.OriginalPairDistanceAtStart)).Append(',');
        sb.Append(ToInvariant(session.OriginalPairCollisionThreshold)).Append(',');
        sb.Append(session.OriginalPairCollisionAtStart ? 1 : 0).Append(',');
        sb.Append(session.OriginalPairEnteredCollision ? 1 : 0).Append(',');
        sb.Append(session.OriginalPairEverCollision ? 1 : 0).Append(',');
        sb.Append(ToInvariant(minDistance)).Append(',');
        sb.Append(ToInvariant(minClearance)).Append(',');
        sb.Append(session.OriginalOtherUserStartedOrdinaryReset ? 1 : 0).Append(',');
        sb.Append(session.OriginalOtherUserOrdinaryResetCount).Append(',');
        sb.Append(session.ThirdPartyCollisionUserIds.Count > 0 ? 1 : 0).Append(',');
        sb.Append(JoinIds(session.ThirdPartyCollisionUserIds)).Append(',');
        sb.Append(session.ThirdPartyOrdinaryResetCount > 0 ? 1 : 0).Append(',');
        sb.Append(session.ThirdPartyOrdinaryResetCount).Append(',');
        sb.Append(JoinIds(session.ThirdPartyOrdinaryResetUserIds));
        sb.AppendLine();

        AppendLineWithHeader(summaryFilePath, SUMMARY_HEADER, sb.ToString());
    }

    private static void AppendDetailRow(
        ExecutionSession session,
        string eventType,
        int contactUserId,
        string pairClassification,
        float distance,
        float threshold,
        bool isIntersecting,
        int ordinaryResetUserId,
        int ordinaryResetOtherUserId,
        string ordinaryResetMode)
    {
        EnsureLogFiles();
        if (session == null || string.IsNullOrEmpty(detailFilePath))
            return;

        StringBuilder sb = new StringBuilder();
        AppendCommonPrefix(sb, session);
        sb.Append(session.ExecutionId).Append(',');
        sb.Append(session.SelectedUserId).Append(',');
        sb.Append(session.OriginalOtherUserId).Append(',');
        sb.Append(Time.frameCount).Append(',');
        sb.Append(ToInvariant(Time.time)).Append(',');
        sb.Append(SanitizeCsv(eventType)).Append(',');
        sb.Append(contactUserId).Append(',');
        sb.Append(SanitizeCsv(pairClassification)).Append(',');
        sb.Append(ToInvariant(distance)).Append(',');
        sb.Append(ToInvariant(threshold)).Append(',');
        sb.Append(isIntersecting ? 1 : 0).Append(',');
        sb.Append(ordinaryResetUserId).Append(',');
        sb.Append(ordinaryResetOtherUserId).Append(',');
        sb.Append(SanitizeCsv(ordinaryResetMode));
        sb.AppendLine();

        AppendLineWithHeader(detailFilePath, DETAIL_HEADER, sb.ToString());
    }

    private static void AppendCommonPrefix(StringBuilder sb, ExecutionSession session)
    {
        sb.Append(DateTime.Now.ToString("yyyyMMddHHmmss.fff", CultureInfo.InvariantCulture)).Append(',');
        sb.Append(ToInvariant(Time.time)).Append(',');
        sb.Append(SanitizeCsv(session.RunId)).Append(',');
        sb.Append(session.EpisodeObjectId).Append(',');
        sb.Append(session.EpisodeSeed == int.MinValue ? "NA" : session.EpisodeSeed.ToString(CultureInfo.InvariantCulture)).Append(',');
        sb.Append(session.OriginTriggerId).Append(',');
    }

    private static void MeasureContact(
        RedirectedUnit selectedUnit,
        RedirectedUnit contactUnit,
        out float distance,
        out float threshold,
        out bool isIntersecting)
    {
        distance = float.NaN;
        threshold = float.NaN;
        isIntersecting = false;
        if (selectedUnit == null || contactUnit == null ||
            selectedUnit.GetRealUser() == null || contactUnit.GetRealUser() == null)
        {
            return;
        }

        Object2D selectedUser = selectedUnit.GetRealUser();
        Object2D contactUser = contactUnit.GetRealUser();
        if (selectedUser.transform2D == null || contactUser.transform2D == null ||
            selectedUser.transform2D.transform == null || contactUser.transform2D.transform == null)
        {
            return;
        }

        distance = Vector2.Distance(selectedUser.transform2D.position, contactUser.transform2D.position);
        if (selectedUser is Circle2D selectedCircle && contactUser is Circle2D contactCircle)
            threshold = selectedCircle.GetRadius() + contactCircle.GetRadius() + 0.02f;

        isIntersecting = selectedUser.IsIntersect(contactUser);
    }

    private static RedirectedUnit[] ResolveUnits()
    {
        return RDWSimulationManager.instance != null
            ? RDWSimulationManager.instance.GetRedirectedUnits
            : null;
    }

    private static RedirectedUnit ResolveUnitByIndex(RedirectedUnit[] units, int userId)
    {
        if (units == null || userId < 0 || userId >= units.Length)
            return null;

        return units[userId];
    }

    private static int ResolveEpisodeSeed()
    {
        return _GCM.GlobalCoordinationManager.instance != null
            ? _GCM.GlobalCoordinationManager.instance.CurrentEpisodeSeed
            : int.MinValue;
    }

    private static string ResolveRunId()
    {
        return _GCM.GM_DataRecord.instance != null
            ? _GCM.GM_DataRecord.instance.GetRunId()
            : string.Empty;
    }

    private static bool ShouldLoggingBeEnabled()
    {
        RDWSimulationManager manager = RDWSimulationManager.instance;
        return manager != null &&
               manager.simulationSetting != null &&
               manager.simulationSetting.enableProactiveResetPairDistanceLogging &&
               _GCM.GM_DataRecord.instance != null;
    }

    private static void EnsureLogFiles()
    {
        if (!string.IsNullOrEmpty(summaryFilePath) && !string.IsNullOrEmpty(detailFilePath))
            return;

        _GCM.GM_DataRecord record = _GCM.GM_DataRecord.instance;
        if (record == null)
            return;

        summaryFilePath = record.GetRunRawLogPath(SUMMARY_FILE_NAME);
        detailFilePath = record.GetRunRawLogPath(DETAIL_FILE_NAME);
    }

    private static void AppendLineWithHeader(string filePath, string header, string line)
    {
        if (string.IsNullOrEmpty(filePath) || string.IsNullOrEmpty(line))
            return;

        string directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        bool shouldWriteHeader = !File.Exists(filePath) || new FileInfo(filePath).Length == 0;
        StringBuilder payload = new StringBuilder();
        if (shouldWriteHeader)
            payload.AppendLine(header);
        payload.Append(line);
        File.AppendAllText(filePath, payload.ToString());
    }

    private static string JoinIds(HashSet<int> ids)
    {
        if (ids == null || ids.Count == 0)
            return string.Empty;

        List<int> ordered = new List<int>(ids);
        ordered.Sort();
        return string.Join(";", ordered.ConvertAll(id => id.ToString(CultureInfo.InvariantCulture)).ToArray());
    }

    private static string ToInvariant(float value)
    {
        if (float.IsNaN(value))
            return "NaN";
        if (float.IsPositiveInfinity(value))
            return "Inf";
        if (float.IsNegativeInfinity(value))
            return "-Inf";

        return value.ToString("F6", CultureInfo.InvariantCulture);
    }

    private static string SanitizeCsv(string value)
    {
        return string.IsNullOrEmpty(value) ? string.Empty : value.Replace(",", "_");
    }
}
