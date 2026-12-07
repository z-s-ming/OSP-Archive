using System;
using UnityEngine;

namespace _GCM
{
    [Serializable]
    public class GlobalCoordinationModuleConfig
    {
        public VelocityModuleConfig Velocity = new VelocityModuleConfig();
    }

    [Serializable]
    public class VelocityModuleConfig
    {
        public bool UseVelocityOffset = false;
        public float AlphaMax = 0.15f;
        public float VMax = 0.6f;
        public float VelocityToOffsetFactor = 0.3f;
        public float MaxVelocityOffsetDist = 0.5f;
        public float StopThreshold = 0.05f;
    }
}

