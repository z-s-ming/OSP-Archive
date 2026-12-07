using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

/// <summary>
/// Optional, observation-only runtime benchmark for ProactiveResetPipeline.Evaluate.
/// Timing is disabled by default and all aggregation/file I/O occurs after the end timestamp.
/// </summary>
public sealed class ProactiveRuntimeBenchmarkRecorder
{
    private const string SummaryFileName = "proactive_runtime_benchmark_summary.csv";
    private const string SamplesFileName = "proactive_runtime_benchmark_samples.csv";

    private struct RuntimeSample
    {
        public int SimulationFrameIndex;
        public long ElapsedTicks;
        public int TriggerCount;
        public int IntentCount;
    }

    private readonly List<RuntimeSample> samples = new List<RuntimeSample>();
    private bool configured;
    private bool exported;
    private int warmupFramesSeen;
    private int warmupFrameCount;
    private int sampleFrameCount;
    private int userCount;
    private bool exportSamples;
    private ProactiveUserResetJudgeMode judgeMode;
    private ProactiveUserResetUserSelectionMode selectionMode;
    private ProactiveResetDirectionMode directionMode;
    private int predictionSampleCount;
    private float fixedDeltaTimeSeconds;
    private bool detailedLoggingEnabled;
    private bool debugVisualizationEnabled;
    private bool roadConflictTuningLoggerEnabled;
    private string benchmarkId = string.Empty;

    public bool TryBeginFrame(
        ProactiveUserResetSettings settings,
        int currentUserCount,
        bool currentDetailedLoggingEnabled,
        bool currentDebugVisualizationEnabled,
        bool currentRoadConflictTuningLoggerEnabled,
        out long startTicks)
    {
        startTicks = 0L;
        if (settings == null ||
            !settings.enableRuntimeBenchmark ||
            !settings.enableStrategy ||
            exported)
        {
            return false;
        }

        if (!configured)
        {
            Configure(
                settings,
                currentUserCount,
                currentDetailedLoggingEnabled,
                currentDebugVisualizationEnabled,
                currentRoadConflictTuningLoggerEnabled);
        }

        if (warmupFramesSeen < warmupFrameCount)
        {
            warmupFramesSeen++;
            return false;
        }

        if (samples.Count >= sampleFrameCount)
            return false;

        // Keep this as the final operation before the existing pipeline call.
        startTicks = Stopwatch.GetTimestamp();
        return true;
    }

    public void EndFrame(
        long startTicks,
        int simulationFrameIndex,
        ProactiveResetFrameResult result)
    {
        // Take the end timestamp before inspecting the result or updating benchmark state.
        long endTicks = Stopwatch.GetTimestamp();
        if (!configured || exported || startTicks <= 0L)
            return;

        samples.Add(new RuntimeSample
        {
            SimulationFrameIndex = simulationFrameIndex,
            ElapsedTicks = Math.Max(0L, endTicks - startTicks),
            TriggerCount = result != null && result.Triggers != null ? result.Triggers.Count : 0,
            IntentCount = result != null && result.Intents != null ? result.Intents.Count : 0
        });

        if (samples.Count >= sampleFrameCount)
            Export("COMPLETE");
    }

    public void FlushPartial()
    {
        if (configured && !exported && samples.Count > 0)
            Export("PARTIAL");
    }

    private void Configure(
        ProactiveUserResetSettings settings,
        int currentUserCount,
        bool currentDetailedLoggingEnabled,
        bool currentDebugVisualizationEnabled,
        bool currentRoadConflictTuningLoggerEnabled)
    {
        configured = true;
        warmupFrameCount = Mathf.Max(0, settings.runtimeBenchmarkWarmupFrames);
        sampleFrameCount = Mathf.Max(1, settings.runtimeBenchmarkSampleFrames);
        userCount = Mathf.Max(0, currentUserCount);
        exportSamples = settings.exportRuntimeBenchmarkSamples;
        judgeMode = settings.judgeMode;
        selectionMode = settings.userSelectionMode;
        directionMode = settings.resetDirectionMode;
        predictionSampleCount = Mathf.Max(0, settings.predictionSampleCount);
        fixedDeltaTimeSeconds = Time.fixedDeltaTime;
        detailedLoggingEnabled = currentDetailedLoggingEnabled;
        debugVisualizationEnabled = currentDebugVisualizationEnabled;
        roadConflictTuningLoggerEnabled = currentRoadConflictTuningLoggerEnabled;
        benchmarkId = DateTime.Now.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
        samples.Capacity = sampleFrameCount;

        Debug.Log(
            $"[ProactiveRuntimeBenchmark] Started: users={userCount}, " +
            $"warmupFrames={warmupFrameCount}, sampleFrames={sampleFrameCount}, " +
            "scope=ProactiveResetPipeline.Evaluate");

        if (detailedLoggingEnabled || debugVisualizationEnabled || roadConflictTuningLoggerEnabled)
        {
            Debug.LogWarning(
                "[ProactiveRuntimeBenchmark] Diagnostic logging or visualization is enabled. " +
                "Disable pair-distance logging, bidirectional collision visualization, and " +
                "RoadConflictTuningLogger before collecting manuscript runtime values.");
        }
    }

    private void Export(string completionStatus)
    {
        if (exported || samples.Count == 0)
            return;

        exported = true;

        List<double> allMicroseconds = new List<double>(samples.Count);
        List<double> triggeredFrameMicroseconds = new List<double>();
        for (int i = 0; i < samples.Count; i++)
        {
            double elapsedMicroseconds = TicksToMicroseconds(samples[i].ElapsedTicks);
            allMicroseconds.Add(elapsedMicroseconds);
            if (samples[i].TriggerCount > 0)
                triggeredFrameMicroseconds.Add(elapsedMicroseconds);
        }

        allMicroseconds.Sort();
        triggeredFrameMicroseconds.Sort();

        string runId = _GCM.GM_DataRecord.instance != null
            ? _GCM.GM_DataRecord.instance.GetRunId()
            : string.Empty;
        string summaryPath = ResolveOutputPath(SummaryFileName);
        string samplesPath = ResolveOutputPath(SamplesFileName);

        string summaryHeader =
            "benchmarkId,status,date,runId,scope,userCount,warmupFrames,requestedSampleFrames," +
            "measuredFrames,stopwatchFrequency,fixedDeltaTimeSeconds,judgeMode,selectionMode," +
            "directionMode,predictionSampleCount,detailedLoggingEnabled,debugVisualizationEnabled," +
            "roadConflictTuningLoggerEnabled,processorType,processorCount,operatingSystem," +
            "unityVersion,meanUs,medianUs,p95Us,maxUs,triggeredFrameCount," +
            "triggeredFrameMeanUs,triggeredFrameP95Us";

        string summaryRow = string.Join(",", new[]
        {
            EscapeCsv(benchmarkId),
            EscapeCsv(completionStatus),
            EscapeCsv(DateTime.Now.ToString("o", CultureInfo.InvariantCulture)),
            EscapeCsv(runId),
            EscapeCsv("ProactiveResetPipeline.Evaluate"),
            userCount.ToString(CultureInfo.InvariantCulture),
            warmupFrameCount.ToString(CultureInfo.InvariantCulture),
            sampleFrameCount.ToString(CultureInfo.InvariantCulture),
            samples.Count.ToString(CultureInfo.InvariantCulture),
            Stopwatch.Frequency.ToString(CultureInfo.InvariantCulture),
            fixedDeltaTimeSeconds.ToString("R", CultureInfo.InvariantCulture),
            EscapeCsv(judgeMode.ToString()),
            EscapeCsv(selectionMode.ToString()),
            EscapeCsv(directionMode.ToString()),
            predictionSampleCount.ToString(CultureInfo.InvariantCulture),
            detailedLoggingEnabled ? "1" : "0",
            debugVisualizationEnabled ? "1" : "0",
            roadConflictTuningLoggerEnabled ? "1" : "0",
            EscapeCsv(SystemInfo.processorType),
            SystemInfo.processorCount.ToString(CultureInfo.InvariantCulture),
            EscapeCsv(SystemInfo.operatingSystem),
            EscapeCsv(Application.unityVersion),
            Mean(allMicroseconds).ToString("F6", CultureInfo.InvariantCulture),
            Median(allMicroseconds).ToString("F6", CultureInfo.InvariantCulture),
            PercentileNearestRank(allMicroseconds, 0.95).ToString("F6", CultureInfo.InvariantCulture),
            allMicroseconds[allMicroseconds.Count - 1].ToString("F6", CultureInfo.InvariantCulture),
            triggeredFrameMicroseconds.Count.ToString(CultureInfo.InvariantCulture),
            FormatOptional(Mean(triggeredFrameMicroseconds)),
            FormatOptional(PercentileNearestRank(triggeredFrameMicroseconds, 0.95))
        });

        AppendRowsWithHeader(summaryPath, summaryHeader, summaryRow + Environment.NewLine);

        if (exportSamples)
        {
            StringBuilder sampleRows = new StringBuilder(samples.Count * 64);
            for (int i = 0; i < samples.Count; i++)
            {
                RuntimeSample sample = samples[i];
                sampleRows
                    .Append(EscapeCsv(benchmarkId)).Append(',')
                    .Append(userCount.ToString(CultureInfo.InvariantCulture)).Append(',')
                    .Append(i.ToString(CultureInfo.InvariantCulture)).Append(',')
                    .Append(sample.SimulationFrameIndex.ToString(CultureInfo.InvariantCulture)).Append(',')
                    .Append(sample.ElapsedTicks.ToString(CultureInfo.InvariantCulture)).Append(',')
                    .Append(TicksToMicroseconds(sample.ElapsedTicks).ToString("F6", CultureInfo.InvariantCulture)).Append(',')
                    .Append(sample.TriggerCount.ToString(CultureInfo.InvariantCulture)).Append(',')
                    .Append(sample.IntentCount.ToString(CultureInfo.InvariantCulture))
                    .AppendLine();
            }

            AppendRowsWithHeader(
                samplesPath,
                "benchmarkId,userCount,sampleIndex,simulationFrameIndex,elapsedTicks,elapsedUs,triggerCount,intentCount",
                sampleRows.ToString());
        }

        Debug.Log(
            $"[ProactiveRuntimeBenchmark] {completionStatus}: users={userCount}, " +
            $"frames={samples.Count}, mean={Mean(allMicroseconds):F3} us, " +
            $"p95={PercentileNearestRank(allMicroseconds, 0.95):F3} us, " +
            $"summary={summaryPath}");
    }

    private static string ResolveOutputPath(string fileName)
    {
        if (_GCM.GM_DataRecord.instance != null)
            return _GCM.GM_DataRecord.instance.GetRunRawLogPath(fileName);

        string folder = Path.Combine(Directory.GetCurrentDirectory(), "CGnA_DataLog", "runtimeBenchmark");
        Directory.CreateDirectory(folder);
        return Path.Combine(folder, fileName);
    }

    private static void AppendRowsWithHeader(string path, string header, string rows)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(rows))
            return;

        string directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        bool writeHeader = !File.Exists(path) || new FileInfo(path).Length == 0;
        StringBuilder payload = new StringBuilder();
        if (writeHeader)
            payload.AppendLine(header);
        payload.Append(rows);
        File.AppendAllText(path, payload.ToString());
    }

    private static double TicksToMicroseconds(long ticks)
    {
        return ticks * 1000000.0 / Stopwatch.Frequency;
    }

    private static double Mean(List<double> sortedValues)
    {
        if (sortedValues == null || sortedValues.Count == 0)
            return double.NaN;

        double sum = 0.0;
        for (int i = 0; i < sortedValues.Count; i++)
            sum += sortedValues[i];
        return sum / sortedValues.Count;
    }

    private static double Median(List<double> sortedValues)
    {
        if (sortedValues == null || sortedValues.Count == 0)
            return double.NaN;

        int middle = sortedValues.Count / 2;
        if ((sortedValues.Count & 1) == 1)
            return sortedValues[middle];
        return (sortedValues[middle - 1] + sortedValues[middle]) * 0.5;
    }

    private static double PercentileNearestRank(List<double> sortedValues, double probability)
    {
        if (sortedValues == null || sortedValues.Count == 0)
            return double.NaN;

        int rank = (int)Math.Ceiling(probability * sortedValues.Count);
        int index = Mathf.Clamp(rank - 1, 0, sortedValues.Count - 1);
        return sortedValues[index];
    }

    private static string FormatOptional(double value)
    {
        return double.IsNaN(value)
            ? string.Empty
            : value.ToString("F6", CultureInfo.InvariantCulture);
    }

    private static string EscapeCsv(string value)
    {
        string safe = value ?? string.Empty;
        if (!safe.Contains(",") && !safe.Contains("\"") && !safe.Contains("\n") && !safe.Contains("\r"))
            return safe;
        return "\"" + safe.Replace("\"", "\"\"") + "\"";
    }
}
