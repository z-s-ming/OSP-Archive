using System.Collections;
using System.Collections.Generic;
using System;
using System.IO;
using UnityEngine;
using Random = UnityEngine.Random;
using UnityEngine.UI;
namespace _GCM
{
    public class GlobalCoordinationManager : MonoBehaviour
    {
        #region singleton pattern
        /// <summary>
        /// Singleton instance
        /// </summary>
        public static GlobalCoordinationManager instance = null;
        #endregion

        #region Simulation Configuration
        [Header("=== Simulation Configuration ===")]
        /// <summary>
        /// Total number of users in the simulation
        /// </summary>
        public int totalUserCount = 2;

        /// <summary>
        /// Radius of the user (agent)
        /// </summary>
        [SerializeField]
        private float userRadius = 0.5f;

        /// <summary>
        /// Width of the shutter (obstacle/boundary)
        /// </summary>
        [SerializeField]
        private float shutterWidth = 0.5f;

        /// <summary>
        /// Max number of episodes to run
        /// </summary>
        public int SimulationCount_max = 100;

        /// <summary>
        /// Target walking distance per user to finish an episode
        /// </summary>
        public float TargetDistancePerUser = 200.0f;

        /// <summary>
        /// Enable mixed exploration logic (if applicable)
        /// </summary>
        public bool bMixedExploration = true;

        [Header("=== Experiment Mode ===")]
        [Tooltip("Use fixed seed file for comparison experiments when enabled; use random experiments when disabled.")]
        [SerializeField]
        private bool bUseCompareExperiment = true;

        [Tooltip("Write the generated real/virtual initial pose and room bounds at every episode start.")]
        [SerializeField]
        private bool bExportEpisodeInitialState = true;

        [Tooltip("Only replay seed-file initialization and export episode_initial_state.csv without running movement/reset simulation.")]
        [SerializeField]
        private bool bExportInitialStateOnlyFromSeedReplay = false;

        private const string CompareSeedFileName = "experiment_seeds_100.txt";
        private readonly List<int> compareExperimentSeeds = new List<int>();
        private bool compareSeedsLoaded = false;
        private int currentEpisodeSeed = int.MinValue;
        private int manualRestartSeedOffset = 0;
        private bool replayNextInitialStateEpisodeScheduled = false;

        /// <summary>
        /// Use Lloyd Relaxation for initial uniform distribution
        /// </summary>
        public bool bEnable_InitPhyUserPosUni = false;

        [Header("=== Module Config ===")]
        [SerializeField] private GlobalCoordinationModuleConfig moduleConfig = new GlobalCoordinationModuleConfig();
        #endregion

        #region Room Dimensions
        [Header("=== Room Settings ===")]
        /// <summary>
        /// Half-width of the physical room
        /// </summary>
        private float physicalRoom_width_half = 0;
        /// <summary>
        /// Half-height of the physical room
        /// </summary>
        private float physicalRoom_height_half = 0;
        /// <summary>
        /// Half-width of the virtual room
        /// </summary>
        private float virtualRoom_width_half = 0;
        /// <summary>
        /// Half-height of the virtual room
        /// </summary>
        private float virtualRoom_height_Half = 0;

        // Legacy / Unused room stats
        private float actual_halfRoomsize_default = 36;
        private float actual_roomhypotenuse = 0.0f;
        #endregion

        #region User Management
        [Header("=== User Management ===")]
        private StateCollector stateCollector;
        private UserRuntimeStateProvider userRuntimeStateProvider;
        #endregion

        #region Statistics & Data Recording
        [Header("=== Statistics Recording ===")]
        private EpisodeService episodeService;
        #endregion

        #region Voronoi & Spatial Partitioning
        [Header("=== Voronoi Data ===")]
        private VoronoiPartitioner voronoiPartitioner;
        private PartitionResult latestPartitionResult;

        /// <summary>
        /// Fixed seed points (if used)
        /// </summary>
        List<Vector2> list_VoronoiSeedPoint_Fixed = new List<Vector2>();

        /// <summary>
        /// Vertices for area segments
        /// </summary>
        public Dictionary<int, List<Vector2>> dic_AreaSegmentsVertex = new Dictionary<int, List<Vector2>>();


        
        private const float eps = 0.001f;
        #endregion

        #region Visualization & Prefabs
        [Header("=== Visualization & Prefabs ===")]
        [SerializeField] private GameObject prefab_VoronoiVertex;
        [SerializeField] private GameObject prefab_VoronoiSeedPoint;
        [SerializeField] private GameObject S2C_CenterPointerObject_Prefab;
        public List<Material> PartitionedSpaceMaterials = new List<Material>();
        [Tooltip("Draw the Voronoi cells as runtime transparent meshes so Game View and Movie Recorder capture them.")]
        [SerializeField] private bool enableRuntimePartitionOverlay = true;
        [Tooltip("Show a screen-space prompt when an active user reset is triggered or starts executing.")]
        [SerializeField] private bool enableProactiveResetPrompt = true;
        [SerializeField] private float proactiveResetPromptDurationSeconds = 2.0f;
        [Tooltip("When enabled, the prompt follows the existing debug-mode switch. Leave disabled for recording demos.")]
        [SerializeField] private bool proactiveResetPromptRequiresDebugMode = false;

        private PartitionVisualizer partitionVisualizer;
        #endregion

        #region Module Runtime
        private VelocityPredictor velocityPredictor;
        private int simulationFrameIndex = 0;

        private GUIStyle resetActionCounterPanelStyle;
        private GUIStyle resetActionCounterTextStyle;
        private GUIStyle proactiveResetPromptPanelStyle;
        private GUIStyle proactiveResetPromptTextStyle;
        private Material runtimePartitionGlMaterial;
        private readonly Rect resetActionCounterPanelRect = new Rect(12f, 12f, 420f, 138f);
        private RDWSimulationManager.ResetActionDebugStats previousResetActionDebugStats;
        private bool hasPreviousResetActionDebugStats = false;
        private const float resetActionHighlightDurationSeconds = 0.8f;
        private float proactiveCounterLastChangedTime = float.NegativeInfinity;
        private float singleCounterLastChangedTime = float.NegativeInfinity;
        private float doubleCounterLastChangedTime = float.NegativeInfinity;
        private float wallCounterLastChangedTime = float.NegativeInfinity;
        private string proactiveResetSignalText = string.Empty;
        private Color proactiveResetSignalColor = new Color(0.98f, 0.55f, 0.12f, 1f);
        private float proactiveResetSignalUntilTime = float.NegativeInfinity;
        private string proactiveResetExecutionText = string.Empty;
        private Color proactiveResetExecutionColor = new Color(1f, 0.20f, 0.16f, 1f);
        private float proactiveResetExecutionUntilTime = float.NegativeInfinity;
        private readonly PerUserProactiveResetCooldown proactiveResetCooldown = new PerUserProactiveResetCooldown();
        private ProactiveResetPipeline proactiveResetPipeline;
        private ProactiveResetIntentDispatcher proactiveResetIntentDispatcher;
        private ProactiveRuntimeBenchmarkRecorder proactiveRuntimeBenchmarkRecorder;
        #endregion

        #region UI References
        [Header("=== UI References ===")]
        /// <summary>
        /// Text for checking the current episode count
        /// </summary>        
        [SerializeField]
        private Text text_currentEpi;
        #endregion

        //------------------------

        private void OnValidate()
        {
            EnsureModuleConfig();
        }

        private void EnsureModuleConfig()
        {
            if (moduleConfig == null) moduleConfig = new GlobalCoordinationModuleConfig();
            if (moduleConfig.Velocity == null) moduleConfig.Velocity = new VelocityModuleConfig();
        }

        private void Awake()
        {
            EnsureModuleConfig();
            instance = this;
            proactiveResetPipeline = new ProactiveResetPipeline(proactiveResetCooldown);
            proactiveResetIntentDispatcher = new ProactiveResetIntentDispatcher(proactiveResetCooldown);

            //Academy.Instance.AutomaticSteppingEnabled = false;
        }

        private void OnEnable()
        {
            Camera.onPostRender += RenderRuntimePartitionOverlay;
        }

        private void OnDisable()
        {
            Camera.onPostRender -= RenderRuntimePartitionOverlay;
        }

        public bool IsExperimentCompleted
        {
            get { return episodeService != null && episodeService.IsExperimentCompleted; }
        }

        public int CurrentCompletedEpisodeCount
        {
            get { return episodeService != null ? episodeService.CurrentSimulationCount : 0; }
        }

        public int CurrentEpisodeSeed
        {
            get { return currentEpisodeSeed; }
        }

        public int CurrentEpisodeSeedVersion
        {
            get { return manualRestartSeedOffset; }
        }

        public void ResetExperimentProgressForManualRestart()
        {
            ResetExperimentProgressForManualRestart(false);
        }

        public void ResetExperimentProgressForManualRestart(bool advanceSeed)
        {
            episodeService?.ResetExperimentProgress();
            if (advanceSeed)
                manualRestartSeedOffset++;
        }

        private void Start()
        {
            EnsureModuleConfig();

            if (GM_DataRecord.instance == null)
            {
                Debug.LogError("GlobalCoordinationManager Start: GM_DataRecord.instance is NULL! Please ensure GM_DataRecord script is attached to an active GameObject in the scene.");
            }
            else
            {
                Debug.Log("GlobalCoordinationManager Start: GM_DataRecord.instance found successfully.");
            }
         
            InitializeInfoDics();
            stateCollector = new StateCollector();
            voronoiPartitioner = new VoronoiPartitioner(totalUserCount, userRadius, shutterWidth, eps);
            episodeService = new EpisodeService(totalUserCount, SimulationCount_max, TargetDistancePerUser, text_currentEpi);
            partitionVisualizer = new PartitionVisualizer(
                totalUserCount,
                prefab_VoronoiVertex,
                prefab_VoronoiSeedPoint,
                S2C_CenterPointerObject_Prefab,
                PartitionedSpaceMaterials,
                false);
            partitionVisualizer.InitializePools();
            EnsureRuntimePartitionGlMaterial();

            InitializeInfoLists(Vector2.zero);

            if(totalUserCount < 3 && bEnable_InitPhyUserPosUni)
            {
                bEnable_InitPhyUserPosUni = false;
            }

            LoadCompareSeedsIfNeeded();

            InitializeVelocityTracker();

            // Manually trigger the first episode during startup.
            ResetEpisode();
        }

        public void SetCompareExperimentMode(bool useCompareExperiment)
        {
            bUseCompareExperiment = useCompareExperiment;
            compareSeedsLoaded = false;
            LoadCompareSeedsIfNeeded();
        }

        private void LoadCompareSeedsIfNeeded()
        {
            if (compareSeedsLoaded)
                return;

            compareSeedsLoaded = true;
            compareExperimentSeeds.Clear();

            if (!bUseCompareExperiment)
                return;

            string filePath = Path.Combine(Application.streamingAssetsPath, CompareSeedFileName);
            if (!File.Exists(filePath))
            {
                Debug.LogWarning($"Compare experiment enabled, but seed file not found: {filePath}. Fallback to random mode.");
                return;
            }

            string[] lines = File.ReadAllLines(filePath);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith("#", StringComparison.Ordinal))
                    continue;

                if (int.TryParse(line, out int seedValue))
                {
                    compareExperimentSeeds.Add(seedValue);
                }
                else
                {
                    Debug.LogWarning($"Invalid seed value at line {i + 1} in {CompareSeedFileName}: {lines[i]}");
                }
            }

            if (compareExperimentSeeds.Count != 100)
            {
                Debug.LogWarning($"Expected 100 seeds in {CompareSeedFileName}, but loaded {compareExperimentSeeds.Count}.");
            }
        }

        private bool TryApplyCompareSeedForEpisode()
        {
            currentEpisodeSeed = int.MinValue;

            if (!bUseCompareExperiment)
                return false;

            LoadCompareSeedsIfNeeded();
            if (compareExperimentSeeds.Count == 0)
                return false;

            int seedIndex = (manualRestartSeedOffset + episodeService.CurrentSimulationCount) % compareExperimentSeeds.Count;
            currentEpisodeSeed = compareExperimentSeeds[seedIndex];
            Random.InitState(currentEpisodeSeed);
            return true;
        }

        private void InitializeVelocityTracker()
        {
            VelocityModuleConfig velocityConfig = moduleConfig.Velocity;
            velocityPredictor = new VelocityPredictor(totalUserCount)
            {
                AlphaMax = velocityConfig.AlphaMax,
                VMax = velocityConfig.VMax,
                VelocityToOffsetFactor = velocityConfig.VelocityToOffsetFactor,
                MaxVelocityOffsetDist = velocityConfig.MaxVelocityOffsetDist,
                StopThreshold = velocityConfig.StopThreshold
            };
        }

        private void OnDestroy()
        {
            proactiveRuntimeBenchmarkRecorder?.FlushPartial();
            ProactiveResetPairOutcomeLogger.ResetSession("MANAGER_DESTROYED");
            ProactiveShadowEventLogger.ResetSession();

            if (voronoiPartitioner != null)
            {
                voronoiPartitioner.Dispose();
                voronoiPartitioner = null;
            }

            if (partitionVisualizer != null)
            {
                partitionVisualizer.Dispose();
                partitionVisualizer = null;
            }

            if (runtimePartitionGlMaterial != null)
            {
                Destroy(runtimePartitionGlMaterial);
                runtimePartitionGlMaterial = null;
            }
        }

        public void ResetEpisode()
        {
            if (episodeService != null && episodeService.IsExperimentCompleted)
            {
                if (RDWSimulationManager.instance != null)
                {
                    RDWSimulationManager.instance.BStart = false;
                }
                return;
            }

            // Close sessions while the current episode's user objects are still valid.
            ProactiveResetPairOutcomeLogger.ResetSession("EPISODE_RESET");

            simulationFrameIndex = 0;

            SetResetParameters();

            if (bExportInitialStateOnlyFromSeedReplay)
                return;

            BidirectionalCollisionRecoverabilityEvaluator.ResetTemporalState();
            VoronoiBoundaryProactiveResetTriggerDetector.ResetTemporalState();
            RecoveryMarginTrendProactiveResetTriggerDetector.ResetTemporalState();
            CoverageSpreadProactiveResetTriggerDetector.ResetTemporalState();
            ProactiveResetEventIdTracker.ResetSession();
            if (proactiveResetPipeline != null)
            {
                proactiveResetPipeline.ClearActiveTriggerSessions();
                ProactiveUserResetSettings proactiveSettings = RDWSimulationManager.instance != null &&
                    RDWSimulationManager.instance.simulationSetting != null
                    ? RDWSimulationManager.instance.simulationSetting.proactiveUserReset
                    : null;
                proactiveResetPipeline.ResetRandomSelectionState(
                    currentEpisodeSeed,
                    proactiveSettings != null ? proactiveSettings.randomSelectionSeed : 0);
            }
            ProactiveTriggerWindowLogger.ResetSession();
            ProactiveCandidateFrameLogger.ResetSession();
            ProactiveShadowEventLogger.ResetSession();
            BidirectionalCollisionDebugVisualizer.ResetSession();
            proactiveResetCooldown.Clear();

        }

        /// <summary>
        /// Main simulation loop. 
        /// This logic now runs in FixedUpdate to drive the simulation.
        /// </summary>
        private void ProcessStep()
        {
            RDWSimulationManager simulationManager = RDWSimulationManager.instance;
            if (simulationManager == null || !simulationManager.BStart)
                return;

            if (episodeService != null && episodeService.IsExperimentCompleted)
            {
                simulationManager.BStart = false;
                return;
            }

            // Safety Check: ensure users are initialized before processing calculation
            if (stateCollector == null)
                return;

            if (!stateCollector.HasReadyUsers(totalUserCount))
                stateCollector.RefreshUsersFromSimulation(totalUserCount);

            if (!stateCollector.HasReadyUsers(totalUserCount))
                return;
  
            FrameState frameState = stateCollector.CaptureFrameState(totalUserCount);
            VelocityModuleConfig velocityConfig = moduleConfig.Velocity;

            AdvanceSimulationFrame();
            UpdateVelocityTracker(frameState, velocityConfig);

            if (TryEndEpisodeIfNeeded())
                return;

            UpdatePartition(frameState, velocityConfig);

            // Removed bEnable_InitPhyUserPosUni one-frame lock logic
            // Removed bOneframetimerblockVoronoi logic

            TryEvaluateBidirectionalRecoverabilityCandidates(latestPartitionResult);
            BidirectionalCollisionDebugVisualizer.Tick();

            /// Simulate the designated redirection controller
            simulationManager.SimulateRDW();
            ProactiveResetPairOutcomeLogger.Tick(simulationManager.GetRedirectedUnits);
            ProactiveShadowEventLogger.Tick();

            // AddRewards(); // Removed
        }

        private void AdvanceSimulationFrame()
        {
            simulationFrameIndex++;
        }

        private void UpdateVelocityTracker(FrameState frameState, VelocityModuleConfig velocityConfig)
        {
            velocityPredictor.AlphaMax = velocityConfig.AlphaMax;
            velocityPredictor.VMax = velocityConfig.VMax;
            velocityPredictor.VelocityToOffsetFactor = velocityConfig.VelocityToOffsetFactor;
            velocityPredictor.MaxVelocityOffsetDist = velocityConfig.MaxVelocityOffsetDist;
            velocityPredictor.StopThreshold = velocityConfig.StopThreshold;
            velocityPredictor.Update(frameState.PhysicalUsers, Time.fixedDeltaTime, velocityConfig.UseVelocityOffset);
        }

        private bool TryEndEpisodeIfNeeded()
        {
            episodeService.SimulationCountMax = SimulationCount_max;
            episodeService.TargetDistancePerUser = TargetDistancePerUser;
            episodeService.Tick(stateCollector);

            bool liveVRCompletedByDistance = TryMarkLiveVRUsersCompleteFromDistance();
            bool shouldEndEpisode = liveVRCompletedByDistance || episodeService.ShouldEndEpisode(stateCollector);
            if (!shouldEndEpisode)
                return false;

            Debug.Log($"Episode Finished. Total Virtual Dist: {stateCollector.CurrentEpisodeTotalDistance}");

            episodeService.FinalizeEpisode(stateCollector);

            if (episodeService.IsExperimentCompleted)
            {
                RDWSimulationManager.instance.BStart = false;
                global::LiveVRNetworkManager liveVRNetworkManager = global::LiveVRNetworkManager.Instance;
                if (liveVRNetworkManager != null && liveVRNetworkManager.IsHost)
                    liveVRNetworkManager.SetExperimentState(global::LiveVRExperimentState.Completed);

                Debug.Log($"Experiment completed at episode {episodeService.CurrentSimulationCount}/{episodeService.SimulationCountMax}. Simulation stopped.");
                return true;
            }

            ResetEpisode();
            return true;
        }

        private bool TryMarkLiveVRUsersCompleteFromDistance()
        {
            global::LiveVRNetworkManager liveVRNetworkManager = global::LiveVRNetworkManager.Instance;
            if (liveVRNetworkManager == null || !liveVRNetworkManager.IsHost || stateCollector == null)
                return false;

            int count = Mathf.Min(totalUserCount, stateCollector.UsersCumulativeDist.Count);
            for (int userId = 0; userId < count; userId++)
            {
                float cumulativeDistance = stateCollector.UsersCumulativeDist[userId];
                if (cumulativeDistance >= TargetDistancePerUser)
                {
                    liveVRNetworkManager.MarkUserRunCompleteFromHost(
                        userId,
                        cumulativeDistance,
                        "gcm_virtual_distance");
                }
            }

            return liveVRNetworkManager.AreAllExpectedUsersRunComplete();
        }

        private void UpdatePartition(FrameState frameState, VelocityModuleConfig velocityConfig)
        {
            IReadOnlyList<Vector3> offsetResult = velocityPredictor.GetOffsets();
            latestPartitionResult = voronoiPartitioner.Build(
                frameState,
                offsetResult,
                Time.deltaTime,
                velocityConfig.UseVelocityOffset,
                physicalRoom_width_half,
                physicalRoom_height_half);

            ApplyPartitionResult(latestPartitionResult);
        }

        private void ApplyPartitionResult(PartitionResult partitionResult)
        {
            if (partitionResult == null)
                return;

            partitionVisualizer.UpdatePartitionVisuals(partitionResult);

            for (int i = 0; i < totalUserCount; i++)
            {
                if (!dic_AreaSegmentsVertex.TryGetValue(i, out List<Vector2> areaVertices))
                {
                    areaVertices = new List<Vector2>();
                    dic_AreaSegmentsVertex[i] = areaVertices;
                }

                areaVertices.Clear();
                if (partitionResult.RegionVertices.TryGetValue(i, out List<Vector2> regionVertices))
                {
                    areaVertices.AddRange(regionVertices);
                }

                if (i >= partitionResult.Centroids.Count)
                    continue;

                if (RDWSimulationManager.instance.GetRedirectedUnits[i].GetRedirector() is S2CRedirector)
                {
                    Vector3 centerPoint = partitionVisualizer.GetCenterPointerPosition(i);
                    ((S2CRedirector)RDWSimulationManager.instance.GetRedirectedUnits[i].GetRedirector()).SetCenterPoint(centerPoint);
                    partitionVisualizer.SetCenterPointerActive(i, true);
                }
                else
                {
                    partitionVisualizer.SetCenterPointerActive(i, false);
                }
            }

        }

        private void TryEvaluateBidirectionalRecoverabilityCandidates(PartitionResult partitionResult)
        {
            RDWSimulationManager simulationManager = RDWSimulationManager.instance;
            if (simulationManager == null || simulationManager.simulationSetting == null)
                return;

            ProactiveUserResetSettings proactiveSettings = simulationManager.simulationSetting.proactiveUserReset ?? new ProactiveUserResetSettings();
            bool proactiveEnabled = proactiveSettings.enableStrategy &&
                                    simulationManager.simulationSetting.bAllowUserReset;
            bool debugVisualizationEnabled = BidirectionalCollisionDebugVisualizer.IsEnabled();
            bool shouldRunPrecheck = proactiveEnabled ||
                                     simulationManager.simulationSetting.enableProactiveResetPairDistanceLogging ||
                                     debugVisualizationEnabled;
            if (!shouldRunPrecheck)
                return;

            if (partitionResult == null || partitionResult.CellAdjacency == null)
                return;

            RedirectedUnit[] units = simulationManager.GetRedirectedUnits;
            if (units == null || units.Length == 0)
                return;

            if (proactiveResetPipeline == null)
            {
                proactiveResetPipeline = new ProactiveResetPipeline(proactiveResetCooldown);
            }

            ProactiveTriggerWindowLogger.Tick();
            ProactiveCandidateFrameLogger.Tick();

            if (proactiveEnabled)
            {
                for (int i = 0; i < units.Length; i++)
                {
                    units[i]?.ClearProactiveUserResetIntent();
                }
            }

            ProactiveResetFrameContext context = new ProactiveResetFrameContext
            {
                Units = units,
                PartitionResult = partitionResult,
                CellAdjacency = partitionResult.CellAdjacency,
                Settings = proactiveSettings,
                FrameIndex = simulationFrameIndex,
                TimeSeconds = Time.time,
                FixedDeltaTime = Time.fixedDeltaTime,
                ProactiveEnabled = proactiveEnabled,
                SuppressExecution = proactiveSettings.shadowMode && proactiveEnabled,
                ShouldRunPrecheck = shouldRunPrecheck,
                DebugVisualizationEnabled = debugVisualizationEnabled
            };

            bool measureRuntime = false;
            long runtimeStartTicks = 0L;
            if (proactiveSettings.enableRuntimeBenchmark)
            {
                if (proactiveRuntimeBenchmarkRecorder == null)
                    proactiveRuntimeBenchmarkRecorder = new ProactiveRuntimeBenchmarkRecorder();

                measureRuntime = proactiveRuntimeBenchmarkRecorder.TryBeginFrame(
                    proactiveSettings,
                    units.Length,
                    simulationManager.simulationSetting.enableProactiveResetPairDistanceLogging,
                    debugVisualizationEnabled,
                    RoadConflictTuningLogger.Instance != null && RoadConflictTuningLogger.Instance.isActiveAndEnabled,
                    out runtimeStartTicks);
            }

            ProactiveResetFrameResult result = proactiveResetPipeline.Evaluate(context);
            if (measureRuntime)
            {
                proactiveRuntimeBenchmarkRecorder.EndFrame(
                    runtimeStartTicks,
                    simulationFrameIndex,
                    result);
            }
            bool shadowMode = context.SuppressExecution;
            LogProactiveResetTriggers(result.Triggers, !shadowMode);
            if (shadowMode)
            {
                LogProactiveShadowEvents(context, result.Intents, units);
            }
            else
            {
                DispatchProactiveResetIntents(result.Intents, units);
            }
        }

        private void LogProactiveResetTriggers(List<ProactiveResetTriggerEvent> triggers, bool showSignal)
        {
            if (triggers == null || triggers.Count == 0)
                return;

            for (int i = 0; i < triggers.Count; i++)
            {
                ProactiveResetTriggerEvent triggerEvent = triggers[i];
                ProactiveTriggerWindowLogger.NotifyTriggerCandidate(
                    triggerEvent.TriggerId,
                    triggerEvent.UnitA,
                    triggerEvent.UnitB,
                    triggerEvent.UnitAId,
                    triggerEvent.UnitBId,
                    triggerEvent.JudgeMode,
                    triggerEvent.HorizonSeconds,
                    triggerEvent.TriggerDistance,
                    triggerEvent.ClosingSpeed,
                    triggerEvent.ConflictBoundaryDistanceA,
                    triggerEvent.ConflictBoundaryDistanceB,
                    triggerEvent.ConflictBoundaryDistancePair,
                    triggerEvent.ReverseWallDistanceA,
                    triggerEvent.ReverseWallDistanceB,
                    triggerEvent.ConflictBoundaryTrendHitCount,
                    triggerEvent.ConflictBoundaryTrendWindowFrames);

                if (showSignal)
                {
                    ShowProactiveResetSignal(
                        "RESET SIGNAL",
                        string.Format("U{0}+U{1}", triggerEvent.UnitAId, triggerEvent.UnitBId),
                        new Color(1f, 0.64f, 0.12f, 1f));
                }
            }
        }

        private void LogProactiveShadowEvents(
            ProactiveResetFrameContext context,
            List<ProactiveResetIntent> intents,
            RedirectedUnit[] units)
        {
            if (context == null || !context.SuppressExecution)
                return;

            if (proactiveResetIntentDispatcher == null)
            {
                proactiveResetIntentDispatcher = new ProactiveResetIntentDispatcher(proactiveResetCooldown);
            }

            List<ProactiveResetIntent> dispatchableIntents =
                proactiveResetIntentDispatcher.CollectDispatchableIntents(
                    intents,
                    units,
                    simulationFrameIndex);

            for (int i = 0; i < dispatchableIntents.Count; i++)
            {
                ProactiveShadowEventLogger.LogWouldDispatch(context, dispatchableIntents[i]);
            }
        }

        private void DispatchProactiveResetIntents(List<ProactiveResetIntent> intents, RedirectedUnit[] units)
        {
            if (proactiveResetIntentDispatcher == null)
            {
                proactiveResetIntentDispatcher = new ProactiveResetIntentDispatcher(proactiveResetCooldown);
            }

            proactiveResetIntentDispatcher.Dispatch(intents, units, simulationFrameIndex);
        }

        public void RegisterProactiveUserResetExecution(int userId, int otherUserId = -1)
        {
            RDWSimulationManager simulationManager = RDWSimulationManager.instance;
            if (simulationManager == null || simulationManager.simulationSetting == null)
                return;

            ProactiveUserResetSettings proactiveSettings = simulationManager.simulationSetting.proactiveUserReset ?? new ProactiveUserResetSettings();
            proactiveResetCooldown.RegisterExecution(
                userId,
                simulationFrameIndex,
                Time.fixedDeltaTime,
                proactiveSettings.executionCooldownSeconds);
            proactiveResetCooldown.RegisterPairExecution(
                userId,
                otherUserId,
                simulationFrameIndex,
                Time.fixedDeltaTime,
                proactiveSettings.pairExecutionCooldownSeconds);
        }

        public void NotifyProactiveResetExecutionStarted(int userId, int otherUserId = -1)
        {
            ShowProactiveResetExecution(
                "RESET ACTIVE",
                string.Format("U{0}  partner U{1}", userId, otherUserId),
                new Color(1f, 0.20f, 0.16f, 1f));
        }

        private int GetUnitIndexById(int unitId)
        {
            RedirectedUnit[] units = RDWSimulationManager.instance != null
                ? RDWSimulationManager.instance.GetRedirectedUnits
                : null;
            if (units == null)
                return -1;

            for (int i = 0; i < units.Length; i++)
            {
                RedirectedUnit unit = units[i];
                if (unit != null && unit.GetID() == unitId)
                    return i;
            }

            return -1;
        }

        private void FixedUpdate()
        {
            ProcessStep();
        }

        public void SetBiCollisionDebugVisualization(bool isEnabled)
        {
            BidirectionalCollisionDebugVisualizer.SetEnabled(isEnabled);
        }

        private void OnDrawGizmos()
        {
            EnsureModuleConfig();

            BidirectionalCollisionDebugVisualizer.DrawGizmos();
            PartitionVisualizer.DrawPartitionAreaGizmos(dic_AreaSegmentsVertex, PartitionedSpaceMaterials);
        }

        private void RenderRuntimePartitionOverlay(Camera camera)
        {
            if (!Application.isPlaying || !enableRuntimePartitionOverlay || latestPartitionResult == null || latestPartitionResult.RegionVertices == null)
                return;

            if (camera == null)
                return;

            EnsureRuntimePartitionGlMaterial();
            if (runtimePartitionGlMaterial == null)
                return;

            runtimePartitionGlMaterial.SetPass(0);
            GL.PushMatrix();
            GL.LoadProjectionMatrix(camera.projectionMatrix);
            GL.modelview = camera.worldToCameraMatrix;

            foreach (KeyValuePair<int, List<Vector2>> region in latestPartitionResult.RegionVertices)
            {
                List<Vector2> vertices = region.Value;
                if (vertices == null || vertices.Count < 3)
                    continue;

                Color fillColor = PartitionVisualizer.ResolvePartitionColor(region.Key, PartitionedSpaceMaterials);
                fillColor.a = 0.28f;
                GL.Begin(GL.TRIANGLES);
                GL.Color(fillColor);
                for (int i = 1; i < vertices.Count - 1; i++)
                {
                    DrawRuntimePartitionVertex(vertices[0]);
                    DrawRuntimePartitionVertex(vertices[i]);
                    DrawRuntimePartitionVertex(vertices[i + 1]);
                }
                GL.End();

                Color outlineColor = fillColor;
                outlineColor.a = 1.0f;
                GL.Begin(GL.LINE_STRIP);
                GL.Color(outlineColor);
                for (int i = 0; i <= vertices.Count; i++)
                {
                    Vector2 vertex = vertices[i % vertices.Count];
                    DrawRuntimePartitionVertex(vertex);
                }
                GL.End();
            }

            GL.PopMatrix();
        }

        private static void DrawRuntimePartitionVertex(Vector2 vertex)
        {
            GL.Vertex3(vertex.x, 0.06f, vertex.y);
        }

        private void EnsureRuntimePartitionGlMaterial()
        {
            if (runtimePartitionGlMaterial != null)
                return;

            Shader shader = Shader.Find("Hidden/Internal-Colored");
            if (shader == null)
                return;

            runtimePartitionGlMaterial = new Material(shader)
            {
                name = "Runtime partition GL overlay",
                hideFlags = HideFlags.HideAndDontSave
            };
            runtimePartitionGlMaterial.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            runtimePartitionGlMaterial.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            runtimePartitionGlMaterial.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            runtimePartitionGlMaterial.SetInt("_ZWrite", 0);
            runtimePartitionGlMaterial.renderQueue = 3000;
        }

        private void OnGUI()
        {
            RDWSimulationManager simulationManager = RDWSimulationManager.instance;
            if (simulationManager == null || simulationManager.simulationSetting == null)
                return;

            if (simulationManager.simulationSetting.useDebugMode)
                DrawResetActionCounter(simulationManager);

            if (enableProactiveResetPrompt &&
                (!proactiveResetPromptRequiresDebugMode || simulationManager.simulationSetting.useDebugMode))
            {
                float signalTime = Time.time;
                bool showExecution = signalTime <= proactiveResetExecutionUntilTime;
                bool showSignal = signalTime <= proactiveResetSignalUntilTime;
                if (showExecution || showSignal)
                    DrawProactiveResetPrompts(showExecution, showSignal);
            }
        }

        private void DrawResetActionCounter(RDWSimulationManager simulationManager)
        {
            EnsureResetActionCounterGuiStyles();

            RDWSimulationManager.ResetActionDebugStats stats = simulationManager.GetResetActionDebugStats();
            int proactiveDelta = hasPreviousResetActionDebugStats ? stats.ProactiveUserResetActionCount - previousResetActionDebugStats.ProactiveUserResetActionCount : 0;
            int singleDelta = hasPreviousResetActionDebugStats ? stats.SingleUserResetActionCount - previousResetActionDebugStats.SingleUserResetActionCount : 0;
            int doubleDelta = hasPreviousResetActionDebugStats ? stats.DoubleUserResetActionCount - previousResetActionDebugStats.DoubleUserResetActionCount : 0;
            int wallDelta = hasPreviousResetActionDebugStats ? stats.WallResetActionCount - previousResetActionDebugStats.WallResetActionCount : 0;

            float now = Time.time;
            if (proactiveDelta > 0) proactiveCounterLastChangedTime = now;
            if (singleDelta > 0) singleCounterLastChangedTime = now;
            if (doubleDelta > 0) doubleCounterLastChangedTime = now;
            if (wallDelta > 0) wallCounterLastChangedTime = now;

            bool proactiveHighlighted = now - proactiveCounterLastChangedTime <= resetActionHighlightDurationSeconds;
            bool singleHighlighted = now - singleCounterLastChangedTime <= resetActionHighlightDurationSeconds;
            bool doubleHighlighted = now - doubleCounterLastChangedTime <= resetActionHighlightDurationSeconds;
            bool wallHighlighted = now - wallCounterLastChangedTime <= resetActionHighlightDurationSeconds;

            string content =
                "Debug Reset Action Counter\n" +
                "Frame: " + Time.frameCount + "\n" +
                FormatCounterLine("USER_RESET Proactive (Action)", stats.ProactiveUserResetActionCount, proactiveHighlighted) + "\n" +
                FormatCounterLine("USER_RESET Single (Action)", stats.SingleUserResetActionCount, singleHighlighted) + "\n" +
                FormatCounterLine("USER_RESET Double (Action)", stats.DoubleUserResetActionCount, doubleHighlighted) + "\n" +
                FormatCounterLine("WALL_RESET (Action)", stats.WallResetActionCount, wallHighlighted);

            Color previousGuiColor = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.65f);
            GUI.Box(resetActionCounterPanelRect, GUIContent.none, resetActionCounterPanelStyle);
            GUI.color = previousGuiColor;
            Rect textRect = new Rect(
                resetActionCounterPanelRect.x + 10f,
                resetActionCounterPanelRect.y + 8f,
                resetActionCounterPanelRect.width - 20f,
                resetActionCounterPanelRect.height - 12f);
            GUI.Label(textRect, content, resetActionCounterTextStyle);

            previousResetActionDebugStats = stats;
            hasPreviousResetActionDebugStats = true;
        }

        private void ShowProactiveResetSignal(string headline, string detail, Color color)
        {
            if (!enableProactiveResetPrompt)
                return;

            proactiveResetSignalText = headline + "  " + detail;
            proactiveResetSignalColor = color;
            proactiveResetSignalUntilTime = Time.time + Mathf.Max(0.25f, proactiveResetPromptDurationSeconds);
        }

        private void ShowProactiveResetExecution(string headline, string detail, Color color)
        {
            if (!enableProactiveResetPrompt)
                return;

            proactiveResetExecutionText = headline + "  " + detail;
            proactiveResetExecutionColor = color;
            proactiveResetExecutionUntilTime = Time.time + Mathf.Max(0.25f, proactiveResetPromptDurationSeconds);
        }

        private void DrawProactiveResetPrompts(bool showExecution, bool showSignal)
        {
            EnsureProactiveResetPromptGuiStyles();

            float width = Mathf.Min(250f, Mathf.Max(190f, Screen.width - 32f));
            float height = 26f;
            float y = 16f;

            if (showExecution)
            {
                DrawProactiveResetPromptLine(
                    proactiveResetExecutionText,
                    proactiveResetExecutionColor,
                    new Rect(Screen.width - width - 16f, y, width, height));
                y += height + 5f;
            }

            if (showSignal)
            {
                DrawProactiveResetPromptLine(
                    proactiveResetSignalText,
                    proactiveResetSignalColor,
                    new Rect(Screen.width - width - 16f, y, width, height));
            }
        }

        private void DrawProactiveResetPromptLine(string text, Color color, Rect panelRect)
        {
            Rect textRect = new Rect(panelRect.x + 6f, panelRect.y + 2f, panelRect.width - 12f, panelRect.height - 4f);

            Color previousGuiColor = GUI.color;
            GUI.color = new Color(color.r, color.g, color.b, 0.75f);
            GUI.Box(panelRect, GUIContent.none, proactiveResetPromptPanelStyle);
            GUI.color = previousGuiColor;
            GUI.Label(textRect, text, proactiveResetPromptTextStyle);
        }

        private void EnsureProactiveResetPromptGuiStyles()
        {
            if (proactiveResetPromptPanelStyle == null)
            {
                proactiveResetPromptPanelStyle = new GUIStyle(GUI.skin.box);
                proactiveResetPromptPanelStyle.normal.background = Texture2D.whiteTexture;
            }

            if (proactiveResetPromptTextStyle == null)
            {
                proactiveResetPromptTextStyle = new GUIStyle(GUI.skin.label);
                proactiveResetPromptTextStyle.fontSize = 11;
                proactiveResetPromptTextStyle.fontStyle = FontStyle.Bold;
                proactiveResetPromptTextStyle.normal.textColor = Color.white;
                proactiveResetPromptTextStyle.alignment = TextAnchor.MiddleCenter;
                proactiveResetPromptTextStyle.richText = false;
                proactiveResetPromptTextStyle.wordWrap = false;
            }
        }

        private void EnsureResetActionCounterGuiStyles()
        {
            if (resetActionCounterPanelStyle == null)
            {
                resetActionCounterPanelStyle = new GUIStyle(GUI.skin.box);
                resetActionCounterPanelStyle.normal.background = Texture2D.whiteTexture;
                resetActionCounterPanelStyle.normal.textColor = Color.white;
            }

            if (resetActionCounterTextStyle == null)
            {
                resetActionCounterTextStyle = new GUIStyle(GUI.skin.label);
                resetActionCounterTextStyle.fontSize = 14;
                resetActionCounterTextStyle.fontStyle = FontStyle.Bold;
                resetActionCounterTextStyle.normal.textColor = Color.white;
                resetActionCounterTextStyle.alignment = TextAnchor.UpperLeft;
                resetActionCounterTextStyle.richText = true;
            }

        }

        private static string FormatCounterLine(string label, int count, bool highlighted)
        {
            string line = label + ": " + count;
            if (!highlighted)
                return line;

            return "<color=#FF5A5A>" + line + "</color>";
        }

        // Heuristic removed
        // public override void Heuristic(in ActionBuffers actionsOut) {}

        /// <summary>
        /// Initialize Dictionary for spatial information
        /// </summary>
        private void InitializeInfoDics()
        {
            for (int i = 0; i < totalUserCount; i++)
            {
                List<Vector2> list = new List<Vector2>();
                dic_AreaSegmentsVertex.Add(i, list);
            }
        }

        /// <summary>
        /// Initialize list for spatial information
        /// </summary>
        /// <param name="_initUserPhyiscalPos"></param>
        private void InitializeInfoLists(Vector2 _initUserPhyiscalPos)
        {
            if (stateCollector != null)
            {
                stateCollector.ResetTracking(totalUserCount, _initUserPhyiscalPos);
            }
        }

        /// <summary>
        /// Reset the parameters
        /// </summary>
        public void SetResetParameters()
        {
            RDWSimulationManager.instance.BStart = false;
            bool seeded = TryApplyCompareSeedForEpisode();
            if (seeded)
            {
                Debug.Log($"[CompareExperiment] Episode {episodeService.CurrentSimulationCount + 1} uses seed {currentEpisodeSeed}.");
            }
            else
            {
                Debug.Log($"[CompareExperiment] Episode {episodeService.CurrentSimulationCount + 1} runs without a fixed compare seed.");
            }

            if (bExportInitialStateOnlyFromSeedReplay)
                RDWSimulationManager.instance.PrepareSimulationEpisode();
            else if (RDWSimulationManager.instance.simulationSetting != null &&
                     RDWSimulationManager.instance.simulationSetting.experimentProfile == ExperimentProfile.LiveUser)
                RDWSimulationManager.instance.PrepareSimulationEpisode();
            else
                RDWSimulationManager.instance.StartSimulation();

            if (!RDWSimulationManager.instance.TryGetRealSpaceHalfExtents(out physicalRoom_width_half, out physicalRoom_height_half))
            {
                physicalRoom_width_half = Mathf.Abs(RDWSimulationManager.instance.simulationSetting.realSpaceSetting.spaceObjectSetting.vertices[0].x);
                physicalRoom_height_half = Mathf.Abs(RDWSimulationManager.instance.simulationSetting.realSpaceSetting.spaceObjectSetting.vertices[0].y);
            }

            virtualRoom_width_half = Mathf.Abs(RDWSimulationManager.instance.simulationSetting.virtualSpaceSetting.spaceObjectSetting.vertices[0].x);
            virtualRoom_height_Half = Mathf.Abs(RDWSimulationManager.instance.simulationSetting.virtualSpaceSetting.spaceObjectSetting.vertices[0].y);

            actual_halfRoomsize_default = physicalRoom_height_half * 2 * physicalRoom_width_half;
            actual_roomhypotenuse = Mathf.Sqrt(Mathf.Pow(physicalRoom_width_half, 2) + Mathf.Pow(physicalRoom_height_half, 2));

            /// refresh pointers for physical user
            stateCollector.RefreshUsersFromSimulation(totalUserCount);

            velocityPredictor.ResetWithUsers(stateCollector.PhysicalUsers);

            //Debug.Log("A");

            if (bEnable_InitPhyUserPosUni && episodeService.CurrentSimulationCount == 0)
            {
                list_VoronoiSeedPoint_Fixed = voronoiPartitioner.BuildInitialUniformSeeds(physicalRoom_width_half, physicalRoom_height_half);
            }

            //Debug.Log("F:" + list_VoronoiSeedPoint_Fixed.Count);

            if (bEnable_InitPhyUserPosUni)
            {
                for (int i = 0; i < totalUserCount; i++)
                {
                    stateCollector.PhysicalUsers[i].transform.position = new Vector3(list_VoronoiSeedPoint_Fixed[i].x, 0.0f, list_VoronoiSeedPoint_Fixed[i].y);
                }

                if(totalUserCount == 4)
                {
                    for (int i = 0; i < totalUserCount; i++)
                    {
                        stateCollector.PhysicalUsers[i].transform.Translate(Vector3.forward * Random.Range(-0.001f, 0.001f));
                    }
                }
            }


            InitializeInfoLists(Vector2.zero);
            voronoiPartitioner.ResetSeedsFromUsers(stateCollector.PhysicalUsers);

            // Update pre-positions to actual user positions to avoid initial distance jump.
            stateCollector.SyncPreAndCurrentToUsers(totalUserCount);
            episodeService.BeginEpisode(stateCollector);

            if (bExportEpisodeInitialState || bExportInitialStateOnlyFromSeedReplay)
            {
                GM_DataRecord.instance?.LogEpisodeInitialState(
                    episodeService.CurrentSimulationCount + 1,
                    currentEpisodeSeed,
                    bExportInitialStateOnlyFromSeedReplay);
            }

            if (bExportInitialStateOnlyFromSeedReplay)
            {
                RDWSimulationManager.instance.BStart = false;
                episodeService.CompleteInitialStateReplayEpisode();
                if (episodeService.IsExperimentCompleted)
                {
                    Debug.Log($"[InitialStateReplay] Completed {episodeService.CurrentSimulationCount}/{episodeService.SimulationCountMax} episodes.");
                }
                else
                {
                    ScheduleNextInitialStateReplayEpisode();
                }
                return;
            }

            InitializeInfoQueues();
        }

        private void ScheduleNextInitialStateReplayEpisode()
        {
            if (replayNextInitialStateEpisodeScheduled)
                return;

            replayNextInitialStateEpisodeScheduled = true;
            StartCoroutine(RunNextInitialStateReplayEpisode());
        }

        private IEnumerator RunNextInitialStateReplayEpisode()
        {
            yield return null;
            replayNextInitialStateEpisodeScheduled = false;
            ResetEpisode();
        }

        /// </summary>
        public void InitializeInfoQueues()
        {
        }

        private void CalculateCircleTangentPoint(out Vector3 P1, Vector3 circleCenterlPoint, Vector3 externalPoint, float radius)
        {
            float distanceBetP_C = Mathf.Sqrt(Mathf.Pow(externalPoint.x - circleCenterlPoint.x, 2) + Mathf.Pow(externalPoint.z - circleCenterlPoint.z, 2));
            float theta = Mathf.Acos(radius / distanceBetP_C);
            float d = Mathf.Atan2(externalPoint.z - circleCenterlPoint.z, externalPoint.x - circleCenterlPoint.x);
            float d1 = d + theta;
            float d2 = d - theta;
            Vector3 T1 = new Vector3(circleCenterlPoint.x + radius * Mathf.Cos(d1), 0.0f, circleCenterlPoint.z + radius * Mathf.Sin(d1));
            Vector3 T2 = new Vector3(circleCenterlPoint.x + radius * Mathf.Cos(d2), 0.0f, circleCenterlPoint.z + radius * Mathf.Sin(d2));

            P1 = T1;
        }

        private bool LineLineIntersection(out Vector3 intersection, Vector3 linePoint1, Vector3 lineVec1, Vector3 linePoint2, Vector3 lineVec2)
        {
            Vector3 lineVec3 = linePoint2 - linePoint1;
            Vector3 crossVec1and2 = Vector3.Cross(lineVec1, lineVec2);
            Vector3 crossVec3and2 = Vector3.Cross(lineVec3, lineVec2);

            float planarFactor = Vector3.Dot(lineVec3, crossVec1and2);

            //is coplanar, and not parallel
            if (Mathf.Abs(planarFactor) < 0.0001f
                    && crossVec1and2.sqrMagnitude > 0.0001f)
            {
                float s = Vector3.Dot(crossVec3and2, crossVec1and2) / crossVec1and2.sqrMagnitude;
                intersection = linePoint1 + (lineVec1 * s);
                return true;
            }
            else
            {
                intersection = Vector3.zero;
                return false;
            }
        }

        private float GetSignedAngle(Vector3 vStart, Vector3 vEnd)
        {
            Vector3 v = vEnd - vStart;

            return Mathf.Atan2(v.y, v.x) * Mathf.Rad2Deg;
        }

        private Vector3 RotateAroundSpecialAxis(Vector3 position, Vector3 center, Vector3 axis, float angle)
        {
            Vector3 point = Quaternion.AngleAxis(angle, axis) * (position - center);
            Vector3 resultVec3 = center + point;

            return resultVec3;
        }

        public static Vector2 rotateVec2D(Vector2 v, float delta)
        {
            return new Vector2(
                v.x * Mathf.Cos(delta) - v.y * Mathf.Sin(delta),
                v.x * Mathf.Sin(delta) + v.y * Mathf.Cos(delta)
            );
        }

    }
}
