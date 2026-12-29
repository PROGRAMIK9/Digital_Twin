using System;
using System.Collections.Generic;

namespace PipeLab.Integration
{
    /// <summary>Which parts water reaches, and how many joints from the source. The same walk as on the server.</summary>
    public static class PipeLabFlowGraph
    {
        public static bool IsPlaced(PipeLabComponentDto component) =>
            component != null && !string.IsNullOrEmpty(component.id) && component.position != null && component.position.Length >= 3;

        /// <summary>The same types as on the server. A burst flag on anything else means nothing.</summary>
        public static bool IsBurst(PipeLabComponentDto part) =>
            part.burst && (part.type == "pipe" || part.type == "curved-pipe" || part.type == "valve");

        public static bool IsShut(PipeLabComponentDto part) => (part.type == "valve" || part.type == "tap") && !part.open;

        /// <summary>
        /// Joints between the source and each part that has water. A closed valve or tap and a burst part are reached
        /// themselves, but nothing beyond them is.
        /// </summary>
        public static Dictionary<string, int> Levels(PipeLabProjectSnapshot project, Func<PipeLabConnectionDto, bool> isSealed)
        {
            var levels = new Dictionary<string, int>(StringComparer.Ordinal);
            var parts = new Dictionary<string, PipeLabComponentDto>(StringComparer.Ordinal);
            string first = null, tank = null;
            foreach (PipeLabComponentDto part in project.components)
            {
                if (!IsPlaced(part)) continue;
                parts[part.id] = part;
                first = first ?? part.id;
                if (tank == null && part.type == "tank") tank = part.id;
            }
            string source = tank ?? first;
            if (source == null) return levels;
            var queue = new Queue<string>();
            levels[source] = 0;
            queue.Enqueue(source);
            while (queue.Count > 0)
            {
                string current = queue.Dequeue();
                if (IsShut(parts[current]) || IsBurst(parts[current])) continue;
                foreach (PipeLabConnectionDto joint in project.connections)
                {
                    if (joint == null) continue;
                    string next = joint.from_component == current ? joint.to_component : joint.to_component == current ? joint.from_component : null;
                    if (next == null || levels.ContainsKey(next) || !parts.ContainsKey(next) || !isSealed(joint)) continue;
                    levels[next] = levels[current] + 1;
                    queue.Enqueue(next);
                }
            }
            return levels;
        }
    }
}
