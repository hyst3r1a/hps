using System;
using System.Collections.Generic;
using UnityEngine;

namespace ARPG.Graph
{
    /// <summary>
    /// Runs its ordered outputs one after another. With no delays downstream this
    /// is effectively simultaneous; a <see cref="DelayNode"/> on one branch only
    /// pauses that branch. Output count is author-configurable.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Flow, "Sequence", "Fires its outputs in order (0,1,2…). The author-friendly replacement for nested effect lists.")]
    public sealed class SequenceNode : SkillNode
    {
        [Min(1)] [SerializeField] private int outputCount = 2;

        public int OutputCount => Mathf.Max(1, outputCount);

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.FlowIn());
            for (int i = 0; i < OutputCount; i++)
                ports.Add(new PortDescriptor($"out{i}", i.ToString(), PortType.Flow, PortDirection.Output));
        }
    }

    /// <summary>
    /// A timing barrier: when flow reaches it, the executor suspends and resumes
    /// the output after <see cref="Delay"/> seconds. Replaces the old
    /// <c>DelayEffect.then</c> nesting — chaining is just Delay → next node.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Flow, "Delay",
        "Waits N seconds, then continues. Barrier for windups, burst cadence, sequencing. " +
        "Wire a Float into Duration to make the wait data-driven; otherwise the inline value is used.")]
    public sealed class DelayNode : SkillNode
    {
        [Tooltip("Fallback wait in seconds, used when the Duration port is unconnected.")]
        [Min(0f)] [SerializeField] private float delay = 0.3f;

        public float Delay => Mathf.Max(0f, delay);

        public override string Title => $"Delay • {delay:0.##}s";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.FlowIn());
            ports.Add(PortDescriptor.In("duration", "Duration", PortType.Float));
            ports.Add(PortDescriptor.FlowOut());
        }
    }

    /// <summary>
    /// Routes flow to <c>true</c> or <c>false</c> based on a boolean condition input
    /// (driven by a predicate node). The baker compiles this to a conditional jump.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Flow, "Branch", "If/else: routes flow based on a Bool condition. e.g. 'if target Burning → A else B'.")]
    public sealed class BranchNode : SkillNode
    {
        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.FlowIn());
            ports.Add(PortDescriptor.In("cond", "Condition", PortType.Bool));
            ports.Add(new PortDescriptor("true", "True", PortType.Flow, PortDirection.Output));
            ports.Add(new PortDescriptor("false", "False", PortType.Flow, PortDirection.Output));
        }
    }

    /// <summary>
    /// Fans flow to all outputs at once (no ordering guarantee). Use when several
    /// independent branches should run concurrently (e.g. parallel delays that join).
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Flow, "Parallel", "Fires all outputs simultaneously (independent concurrent branches).")]
    public sealed class ParallelNode : SkillNode
    {
        [Min(2)] [SerializeField] private int outputCount = 2;

        public int OutputCount => Mathf.Max(2, outputCount);

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.FlowIn());
            for (int i = 0; i < OutputCount; i++)
                ports.Add(new PortDescriptor($"out{i}", i.ToString(), PortType.Flow, PortDirection.Output));
        }
    }

    /// <summary>
    /// Diagnostic node: prints a message to the Unity Console when execution reaches
    /// it. Includes a context summary (User, Origin, Target) so you can confirm
    /// the graph is running and what state it sees. Remove or disable before shipping.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Flow, "Log",
        "Debug only — prints a message + context snapshot to the Unity Console when flow reaches this node.")]
    public sealed class LogNode : SkillNode
    {
        [SerializeField] private string message = "Log";

        [Tooltip("Also print User, Origin position, and Target to the console.")]
        [SerializeField] private bool includeContext = true;

        public string Message        => message;
        public bool   IncludeContext => includeContext;

        public override string Title => $"Log • \"{message}\"";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.FlowIn());
            ports.Add(PortDescriptor.FlowOut());
        }
    }
}
