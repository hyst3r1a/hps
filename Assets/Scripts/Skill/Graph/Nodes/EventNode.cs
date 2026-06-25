using System;
using System.Collections.Generic;
using UnityEngine;

namespace ARPG.Graph
{
    /// <summary>
    /// A graph entry point. Each <see cref="SkillTrigger"/> the skill responds to
    /// has one event node whose single flow output roots the program baked for
    /// that trigger. <see cref="SkillTrigger.OnActivate"/> is the primary cast root.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Event, "Event", "Entry point for a skill trigger (OnActivate / OnTick / OnEnd …).")]
    public sealed class EventNode : SkillNode
    {
        [SerializeField] private SkillTrigger trigger = SkillTrigger.OnActivate;

        public SkillTrigger Trigger => trigger;

        public override string Title => $"Event • {trigger}";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.FlowOut());
        }
    }
}
