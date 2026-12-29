using System;
using System.Collections.Generic;
using UnityEngine;

namespace PipeLab.Integration
{
    /// <summary>A port that can be joined. Own ports are in the part's space, targets in project space.</summary>
    public struct PipeLabSnapPort
    {
        public string componentId;
        public string portId;
        public Vector3 position;
        public Vector3 direction;
    }

    /// <summary>
    /// Ports and joints for a part that is newly added from the palette. Moving an existing part is decided by
    /// <see cref="PipeLabDropPlanner"/>. No scene objects, so it can be tested on plain data.
    /// </summary>
    public static class PipeLabSnapPlanner
    {
        public static void CollectOwnPorts(PipeLabComponentDto part, List<PipeLabSnapPort> into)
        {
            into.Clear();
            if (part?.ports == null) return;
            foreach (PipeLabPortDto port in part.ports)
                // Of ports that share an id only the first counts, as everywhere else.
                if (IsUsable(part, port) && !into.Exists(known => known.portId == port.id))
                    into.Add(new PipeLabSnapPort
                    {
                        componentId = part.id, portId = port.id, position = PipeLabCoordinates.ToUnity(port.position),
                        direction = PipeLabJoints.LocalDirection(part.type, port)
                    });
        }

        /// <summary>
        /// Free ports of the other parts. Only a sealed joint occupies a port, and joints of the moving part itself do
        /// not count, because it is being taken out of them.
        /// </summary>
        public static void CollectTargets(PipeLabProjectSnapshot project, string partId, Func<string, bool> unavailable,
            List<PipeLabSnapPort> into)
        {
            into.Clear();
            if (project?.components == null) return;
            HashSet<(string, string)> occupied = Occupied(project, partId);
            foreach (PipeLabComponentDto other in project.components)
            {
                if (other?.ports == null || other.id == partId || (unavailable != null && unavailable(other.id))) continue;
                foreach (PipeLabPortDto port in other.ports)
                {
                    if (!IsUsable(other, port) || occupied.Contains((other.id, port.id)) ||
                        !PipeLabJoints.TryGetPort(other, port.id, out Vector3 position, out Vector3 direction)) continue;
                    into.Add(new PipeLabSnapPort { componentId = other.id, portId = port.id, position = position, direction = direction });
                }
            }
        }

        /// <summary>
        /// Joints to delete and to make, now that the part has its final pose in the project: its broken joints go, and
        /// every free port of it that seals with another free port is joined, closest first.
        /// </summary>
        public static void PlanJoints(PipeLabProjectSnapshot project, string partId, Func<string, bool> unavailable,
            List<PipeLabConnectionDto> remove, List<PipeLabConnectionDto> add)
        {
            remove.Clear();
            add.Clear();
            PipeLabComponentDto part = PipeLabJoints.Find(project, partId);
            if (part == null) return;
            PipeLabConnectionDto[] connections = project.connections ?? Array.Empty<PipeLabConnectionDto>();
            foreach (PipeLabConnectionDto connection in connections)
                if (connection != null && (connection.from_component == partId || connection.to_component == partId) &&
                    !PipeLabJoints.IsSealed(project, connection)) remove.Add(connection);
            if (part.ports == null || project.components == null) return;

            HashSet<(string, string)> occupied = Occupied(project, null);
            while (true)
            {
                float best = float.MaxValue;
                PipeLabConnectionDto joint = null;
                foreach (PipeLabPortDto own in part.ports)
                {
                    if (!IsUsable(part, own) || occupied.Contains((partId, own.id)) ||
                        !PipeLabJoints.TryGetPort(part, own.id, out Vector3 position, out Vector3 direction)) continue;
                    foreach (PipeLabComponentDto other in project.components)
                    {
                        if (other?.ports == null || other.id == partId || (unavailable != null && unavailable(other.id))) continue;
                        foreach (PipeLabPortDto port in other.ports)
                        {
                            if (!IsUsable(other, port) || occupied.Contains((other.id, port.id)) ||
                                !PipeLabJoints.TryGetPort(other, port.id, out Vector3 otherPosition, out Vector3 otherDirection) ||
                                !PipeLabJoints.IsSealed(position, direction, otherPosition, otherDirection)) continue;
                            float distance = Vector3.Distance(position, otherPosition);
                            if (distance >= best) continue;
                            best = distance;
                            joint = new PipeLabConnectionDto
                            {
                                from_component = other.id, from_port = port.id, to_component = partId, to_port = own.id
                            };
                        }
                    }
                }
                if (joint == null) return;
                joint.id = Guid.NewGuid().ToString();
                add.Add(joint);
                occupied.Add((joint.from_component, joint.from_port));
                occupied.Add((joint.to_component, joint.to_port));
                // Whatever else still claims one of these ports was not sealed, or the port would not have been free.
                foreach (PipeLabConnectionDto stale in connections)
                    if (stale != null && !remove.Contains(stale) && (Uses(stale, joint.from_component, joint.from_port) ||
                        Uses(stale, joint.to_component, joint.to_port))) remove.Add(stale);
            }
        }

        private static HashSet<(string, string)> Occupied(PipeLabProjectSnapshot project, string exceptPart)
        {
            var occupied = new HashSet<(string, string)>();
            if (project.connections == null) return occupied;
            foreach (PipeLabConnectionDto connection in project.connections)
            {
                if (connection == null || (exceptPart != null &&
                    (connection.from_component == exceptPart || connection.to_component == exceptPart)) ||
                    !PipeLabJoints.IsSealed(project, connection)) continue;
                occupied.Add((connection.from_component, connection.from_port));
                occupied.Add((connection.to_component, connection.to_port));
            }
            return occupied;
        }

        private static bool Uses(PipeLabConnectionDto connection, string component, string port) =>
            (connection.from_component == component && connection.from_port == port) ||
            (connection.to_component == component && connection.to_port == port);

        private static bool IsUsable(PipeLabComponentDto component, PipeLabPortDto port) =>
            port?.position != null && port.position.Length >= 3 && PipeLabJoints.IsConnectable(component.type, port.id);
    }
}
