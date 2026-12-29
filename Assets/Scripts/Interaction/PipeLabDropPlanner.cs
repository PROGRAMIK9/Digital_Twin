using System;
using System.Collections.Generic;
using UnityEngine;

namespace PipeLab.Integration
{
    /// <summary>A part and the pose it would have. Poses are Unity-space project units.</summary>
    public sealed class PipeLabPlacedPart
    {
        public PipeLabComponentDto dto;
        public Vector3 position;
        public Quaternion rotation;
        public string Id => dto.id;
    }

    /// <summary>What the network becomes when a part is let go. Nothing in the project itself has changed yet.</summary>
    public sealed class PipeLabDrop
    {
        public List<PipeLabPlacedPart> parts;
        public List<PipeLabConnectionDto> connections;
        public readonly List<PipeLabPlacedPart> elbows = new List<PipeLabPlacedPart>();
        public readonly List<PipeLabPlacedPart> moved = new List<PipeLabPlacedPart>();
        public readonly List<PipeLabConnectionDto> added = new List<PipeLabConnectionDto>();
        public readonly List<PipeLabConnectionDto> removed = new List<PipeLabConnectionDto>();
        /// <summary>True when the part jumped to an open end, which is at <see cref="target"/>.</summary>
        public bool snapped;
        public Vector3 target;

        public PipeLabPlacedPart Find(string id) => parts.Find(part => part.Id == id);
    }

    /// <summary>
    /// The website's snapping rules: dropPart, nearestEnd, insertElbows, corneredEdges and cornerPose in
    /// src/domain/placement.ts. Keep the two in step. No scene objects, so it can be tested on plain data.
    /// </summary>
    public static class PipeLabDropPlanner
    {
        private const float Reach = 1f;
        // An end also counts when it looks close from the camera: radians off the line of sight, and units in depth.
        private const float Sight = 0.048f, SightDepth = 4f;
        // Joints of a snapped part that are at most this far apart are kept: their parts follow.
        private const float Follow = 1.3f;
        private const float CornerGap = 0.25f, CornerLimit = 0.35f, CornerPenalty = 0.15f;

        /// <summary>Ports of an elbow, as in the website's catalog.</summary>
        public static PipeLabPortDto[] ElbowPorts() => new[] { ElbowPort("inlet", -0.62f, 0f), ElbowPort("outlet", 0f, -0.62f) };

        /// <param name="unavailable">Parts that must stay as they are, because another hand holds them.</param>
        /// <param name="eye">Camera position in the same space as the pose, or null.</param>
        public static PipeLabDrop Drop(PipeLabProjectSnapshot project, string partId, Pose pose, Vector3? eye = null,
            Func<string, bool> unavailable = null)
        {
            List<PipeLabPlacedPart> parts = Place(project);
            var edges = new List<PipeLabConnectionDto>(project.connections ?? Array.Empty<PipeLabConnectionDto>());
            PipeLabPlacedPart part = Find(parts, partId);
            if (part == null) return null;
            part.position = pose.position;
            part.rotation = pose.rotation;

            var fixedParts = new HashSet<string>(StringComparer.Ordinal);
            if (unavailable != null)
                foreach (PipeLabPlacedPart other in parts)
                    if (other != part && unavailable(other.Id)) fixedParts.Add(other.Id);

            bool Touches(PipeLabConnectionDto edge) => edge.from_component == partId || edge.to_component == partId;
            bool snapped = NearestEnd(part, parts, edges, eye, fixedParts, out PipeLabPortDto mine, out PipeLabPlacedPart mate,
                out PipeLabPortDto matePort, out bool corner);
            Vector3 target = Vector3.zero;
            if (snapped)
            {
                target = World(mate, matePort);
                if (corner) part.position += target - World(part, mine);
                else Attach(part, mine, target, Outward(mate, matePort));
                Join(edges, mate.Id, matePort.id, partId, mine.id);

                // Parts that were joined to this one and are still near come along, with everything sealed behind them.
                var holding = new List<PipeLabConnectionDto>();
                foreach (PipeLabConnectionDto edge in edges)
                {
                    if (!Touches(edge)) { if (IsSealed(parts, edge)) holding.Add(edge); }
                    else if (!Uses(edge, partId, mine.id) && Ends(parts, edge, out Vector3 a, out Vector3 outA, out Vector3 b, out Vector3 outB) &&
                        Vector3.Distance(a, b) <= Follow && !IsCorner(outA, outB)) holding.Add(edge);
                }
                Realign(partId, parts, holding, fixedParts, mate.Id);
            }

            JoinFreeEnds(part, parts, edges, fixedParts);

            List<PipeLabConnectionDto> bent = Cornered(parts, edges).FindAll(Touches);
            List<PipeLabConnectionDto> rest = edges.FindAll(edge => !bent.Contains(edge));
            List<PipeLabConnectionDto> joints = rest.FindAll(edge => IsSealed(parts, edge));
            joints.AddRange(bent);
            var halves = new List<PipeLabConnectionDto>();
            Elbow(parts, joints, halves, snapped ? mate.Id : null, fixedParts);
            // Joints of this part that were pulled apart are gone; other people's open joints stay as they were.
            List<PipeLabConnectionDto> next = rest.FindAll(edge => !Touches(edge) || IsSealed(parts, edge));
            next.AddRange(halves);
            PipeLabDrop drop = Difference(project, parts, next);
            drop.snapped = snapped;
            drop.target = target;
            return drop;
        }

        /// <summary>Puts an elbow into every joint that meets at a corner. The tank's side stays, the other side moves along.</summary>
        public static PipeLabDrop InsertElbows(PipeLabProjectSnapshot project)
        {
            List<PipeLabPlacedPart> parts = Place(project);
            var edges = new List<PipeLabConnectionDto>(project.connections ?? Array.Empty<PipeLabConnectionDto>());
            Elbow(parts, edges, new List<PipeLabConnectionDto>(), null, new HashSet<string>());
            return Difference(project, parts, edges);
        }

        /// <summary>World positions of every end that is not sealed. Tap spouts are not ends.</summary>
        public static void CollectOpenEnds(PipeLabDrop drop, string exceptPart, List<Vector3> into)
        {
            into.Clear();
            HashSet<(string, string)> used = UsedPorts(drop.parts, drop.connections, null);
            foreach (PipeLabPlacedPart part in drop.parts)
            {
                if (part.dto.ports == null || part.Id == exceptPart) continue;
                foreach (PipeLabPortDto port in part.dto.ports)
                    if (IsUsable(part, port) && !used.Contains((part.Id, port.id))) into.Add(World(part, port));
            }
        }

        private static bool NearestEnd(PipeLabPlacedPart part, List<PipeLabPlacedPart> parts, List<PipeLabConnectionDto> edges,
            Vector3? eye, HashSet<string> fixedParts, out PipeLabPortDto bestMine, out PipeLabPlacedPart bestOther,
            out PipeLabPortDto bestPort, out bool bestCorner)
        {
            bestMine = bestPort = null;
            bestOther = null;
            bestCorner = false;
            if (part.dto.ports == null) return false;
            HashSet<(string, string)> used = UsedPorts(parts, edges, part.Id);
            float best = float.PositiveInfinity;
            foreach (PipeLabPortDto mine in part.dto.ports)
            {
                if (!IsUsable(part, mine)) continue;
                Vector3 from = World(part, mine), facing = Outward(part, mine);
                foreach (PipeLabPlacedPart other in parts)
                {
                    if (other == part || other.dto.ports == null || fixedParts.Contains(other.Id)) continue;
                    foreach (PipeLabPortDto port in other.dto.ports)
                    {
                        if (!IsUsable(other, port) || used.Contains((other.Id, port.id))) continue;
                        Vector3 to = World(other, port);
                        float distance = Vector3.Distance(from, to);
                        float score = distance <= Reach ? distance : float.PositiveInfinity;
                        if (eye.HasValue)
                        {
                            float away = Vector3.Distance(from, eye.Value);
                            Vector3 sight = (from - eye.Value).normalized, offset = to - eye.Value;
                            float along = Mathf.Max(0f, Vector3.Dot(offset, sight));
                            float aside = Vector3.Distance(offset, sight * along), depth = Mathf.Abs(offset.magnitude - away);
                            if (aside <= Sight * away && depth <= SightDepth) score = Mathf.Min(score, aside + depth * 0.15f);
                        }
                        if (float.IsPositiveInfinity(score)) continue;
                        Vector3 outward = Outward(other, port);
                        // An elbow turns to fit; anything else keeps the way it lies and gets an elbow.
                        bool corner = part.dto.type != "curved-pipe" && IsCorner(facing, outward);
                        // A tank stays upright.
                        if (part.dto.type == "tank" && !corner && Vector3.Dot(facing, outward) > PipeLabJoints.FacingLimit) continue;
                        if (corner) score += CornerPenalty;
                        if (score >= best) continue;
                        best = score;
                        bestMine = mine;
                        bestOther = other;
                        bestPort = port;
                        bestCorner = corner;
                    }
                }
            }
            return bestOther != null;
        }

        // Every free end of the part that now meets another, straight or at a corner.
        private static void JoinFreeEnds(PipeLabPlacedPart part, List<PipeLabPlacedPart> parts, List<PipeLabConnectionDto> edges,
            HashSet<string> fixedParts)
        {
            if (part.dto.ports == null) return;
            HashSet<(string, string)> used = UsedPorts(parts, edges, null);
            foreach (PipeLabPortDto port in part.dto.ports)
            {
                if (!IsUsable(part, port) || used.Contains((part.Id, port.id))) continue;
                Vector3 position = World(part, port), facing = Outward(part, port);
                foreach (PipeLabPlacedPart other in parts)
                {
                    if (other == part || other.dto.ports == null || fixedParts.Contains(other.Id)) continue;
                    PipeLabPortDto match = Array.Find(other.dto.ports, p => IsUsable(other, p) && !used.Contains((other.Id, p.id)) &&
                        (PipeLabJoints.IsSealed(World(other, p), Outward(other, p), position, facing) ||
                         (Vector3.Distance(World(other, p), position) <= CornerGap && IsCorner(Outward(other, p), facing))));
                    if (match == null) continue;
                    Join(edges, other.Id, match.id, part.Id, port.id);
                    used.Add((part.Id, port.id));
                    used.Add((other.Id, match.id));
                    break;
                }
            }
        }

        // Replaces each cornered edge by an elbow and two edges, which are also added to halves.
        private static void Elbow(List<PipeLabPlacedPart> parts, List<PipeLabConnectionDto> edges, List<PipeLabConnectionDto> halves,
            string anchor, HashSet<string> fixedParts)
        {
            foreach (PipeLabConnectionDto edge in Cornered(parts, edges))
            {
                Dictionary<string, int> depth = Depths(anchor, parts, edges);
                int from = depth.TryGetValue(edge.from_component, out int d) ? d : int.MaxValue;
                int to = depth.TryGetValue(edge.to_component, out d) ? d : int.MaxValue;
                bool forward = from <= to;
                PipeLabPlacedPart up = Find(parts, forward ? edge.from_component : edge.to_component);
                PipeLabPlacedPart down = Find(parts, forward ? edge.to_component : edge.from_component);
                PipeLabPortDto upPort = PortOf(up, forward ? edge.from_port : edge.to_port);
                PipeLabPortDto downPort = PortOf(down, forward ? edge.to_port : edge.from_port);

                PipeLabPortDto[] ports = ElbowPorts();
                Pose pose = CornerPose(ports[0], ports[1], World(up, upPort), Outward(up, upPort), Outward(down, downPort));
                var elbow = new PipeLabPlacedPart
                {
                    dto = new PipeLabComponentDto
                    {
                        id = Guid.NewGuid().ToString(), type = "curved-pipe", material = "PVC", diameter = 0.25f, length = 1.2f,
                        max_pressure = 70f, open = true, opening = 1f, status = "normal", ports = ports
                    },
                    position = pose.position, rotation = pose.rotation
                };
                PipeLabConnectionDto first = NewEdge(up.Id, upPort.id, elbow.Id, ports[0].id);
                PipeLabConnectionDto second = NewEdge(elbow.Id, ports[1].id, down.Id, downPort.id);
                // Only parts that are really joined move together.
                List<PipeLabConnectionDto> holding = edges.FindAll(e => IsSealed(parts, e));
                holding.Add(first);
                holding.Add(second);
                parts.Add(elbow);
                Realign(elbow.Id, parts, holding, fixedParts, up.Id);
                edges.Remove(edge);
                edges.Add(first);
                edges.Add(second);
                halves.Add(first);
                halves.Add(second);
            }
        }

        /// <summary>Where an elbow has to sit so near meets an end pointing along up, and far one pointing along down.</summary>
        public static Pose CornerPose(PipeLabPortDto near, PipeLabPortDto far, Vector3 world, Vector3 up, Vector3 down)
        {
            Vector3 goal = -up, exit = -down;
            Quaternion first = PipeLabSnapMath.FromTo(PipeLabJoints.LocalDirection("curved-pipe", near), goal);
            Vector3 turned = first * PipeLabJoints.LocalDirection("curved-pipe", far);
            float angle = Mathf.Atan2(Vector3.Dot(goal, Vector3.Cross(turned, exit)), Vector3.Dot(turned, exit)) * Mathf.Rad2Deg;
            Quaternion rotation = Quaternion.AngleAxis(angle, goal) * first;
            return new Pose(world - rotation * PipeLabCoordinates.ToUnity(near.position), rotation);
        }

        // Moves, and turns where needed, every part reachable from start so that each joint meets exactly.
        private static void Realign(string start, List<PipeLabPlacedPart> parts, List<PipeLabConnectionDto> edges,
            HashSet<string> fixedParts, string anchor)
        {
            var visited = new HashSet<string>(fixedParts, StringComparer.Ordinal) { start, anchor };
            var queue = new Queue<string>();
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                PipeLabPlacedPart current = Find(parts, queue.Dequeue());
                foreach (PipeLabConnectionDto edge in edges)
                {
                    bool isFrom = edge.from_component == current.Id;
                    if (!isFrom && edge.to_component != current.Id) continue;
                    string nextId = isFrom ? edge.to_component : edge.from_component;
                    if (visited.Contains(nextId)) continue;
                    PipeLabPlacedPart next = Find(parts, nextId);
                    PipeLabPortDto port = PortOf(current, isFrom ? edge.from_port : edge.to_port);
                    PipeLabPortDto nextPort = PortOf(next, isFrom ? edge.to_port : edge.from_port);
                    if (port == null || nextPort == null) continue;
                    Attach(next, nextPort, World(current, port), Outward(current, port));
                    visited.Add(nextId);
                    queue.Enqueue(nextId);
                }
            }
        }

        // Turned as little as possible, and moved, so the port meets outward at world. A tank is only moved.
        private static void Attach(PipeLabPlacedPart part, PipeLabPortDto port, Vector3 world, Vector3 outward)
        {
            if (part.dto.type != "tank" && Vector3.Dot(Outward(part, port), outward) > -0.999f)
                part.rotation = PipeLabSnapMath.Orient(part.rotation, PipeLabJoints.LocalDirection(part.dto.type, port), -outward);
            part.position = world - part.rotation * PipeLabCoordinates.ToUnity(port.position);
        }

        private static List<PipeLabConnectionDto> Cornered(List<PipeLabPlacedPart> parts, List<PipeLabConnectionDto> edges) =>
            edges.FindAll(edge => Ends(parts, edge, out Vector3 a, out Vector3 outA, out Vector3 b, out Vector3 outB) &&
                Vector3.Distance(a, b) <= CornerGap && IsCorner(outA, outB));

        private static bool IsCorner(Vector3 a, Vector3 b) => Mathf.Abs(Vector3.Dot(a, b)) < CornerLimit;

        // Joins two ports in place of whatever else was recorded for either of them.
        private static void Join(List<PipeLabConnectionDto> edges, string from, string fromPort, string to, string toPort)
        {
            if (edges.Exists(edge => Uses(edge, from, fromPort) && Uses(edge, to, toPort))) return;
            edges.RemoveAll(edge => Uses(edge, from, fromPort) || Uses(edge, to, toPort));
            edges.Add(NewEdge(from, fromPort, to, toPort));
        }

        private static PipeLabConnectionDto NewEdge(string from, string fromPort, string to, string toPort) => new PipeLabConnectionDto
        {
            id = Guid.NewGuid().ToString(), from_component = from, from_port = fromPort, to_component = to, to_port = toPort
        };

        private static bool Uses(PipeLabConnectionDto edge, string part, string port) =>
            (edge.from_component == part && edge.from_port == port) || (edge.to_component == part && edge.to_port == port);

        private static HashSet<(string, string)> UsedPorts(List<PipeLabPlacedPart> parts, List<PipeLabConnectionDto> edges, string exceptPart)
        {
            var used = new HashSet<(string, string)>();
            foreach (PipeLabConnectionDto edge in edges)
            {
                if (edge.from_component == exceptPart || edge.to_component == exceptPart || !IsSealed(parts, edge)) continue;
                used.Add((edge.from_component, edge.from_port));
                used.Add((edge.to_component, edge.to_port));
            }
            return used;
        }

        private static Dictionary<string, int> Depths(string anchor, List<PipeLabPlacedPart> parts, List<PipeLabConnectionDto> edges)
        {
            var depths = new Dictionary<string, int>(StringComparer.Ordinal);
            var queue = new Queue<string>();
            foreach (PipeLabPlacedPart part in parts)
                if (anchor != null ? part.Id == anchor : part.dto.type == "tank") { depths[part.Id] = 0; queue.Enqueue(part.Id); }
            while (queue.Count > 0)
            {
                string id = queue.Dequeue();
                foreach (PipeLabConnectionDto edge in edges)
                {
                    string other = edge.from_component == id ? edge.to_component : edge.to_component == id ? edge.from_component : null;
                    if (other == null || depths.ContainsKey(other)) continue;
                    depths[other] = depths[id] + 1;
                    queue.Enqueue(other);
                }
            }
            return depths;
        }

        private static List<PipeLabPlacedPart> Place(PipeLabProjectSnapshot project)
        {
            var parts = new List<PipeLabPlacedPart>();
            foreach (PipeLabComponentDto dto in project.components)
                if (dto != null) parts.Add(new PipeLabPlacedPart
                {
                    dto = dto, position = PipeLabCoordinates.ToUnity(dto.position),
                    rotation = PipeLabCoordinates.ToUnityRotation(dto.rotation, dto.rotation3)
                });
            return parts;
        }

        private static PipeLabDrop Difference(PipeLabProjectSnapshot project, List<PipeLabPlacedPart> parts, List<PipeLabConnectionDto> edges)
        {
            var drop = new PipeLabDrop { parts = parts, connections = edges };
            foreach (PipeLabPlacedPart part in parts)
            {
                if (PipeLabJoints.Find(project, part.Id) == null) { drop.elbows.Add(part); continue; }
                Quaternion old = PipeLabCoordinates.ToUnityRotation(part.dto.rotation, part.dto.rotation3), now = part.rotation;
                float sign = old.x * now.x + old.y * now.y + old.z * now.z + old.w * now.w < 0f ? -1f : 1f;
                float turned = Mathf.Abs(old.x - sign * now.x) + Mathf.Abs(old.y - sign * now.y) +
                               Mathf.Abs(old.z - sign * now.z) + Mathf.Abs(old.w - sign * now.w);
                // Below this it is only rounding.
                if (Vector3.Distance(part.position, PipeLabCoordinates.ToUnity(part.dto.position)) > 0.0001f || turned > 0.0001f) drop.moved.Add(part);
            }
            PipeLabConnectionDto[] before = project.connections ?? Array.Empty<PipeLabConnectionDto>();
            foreach (PipeLabConnectionDto edge in edges) if (Array.IndexOf(before, edge) < 0) drop.added.Add(edge);
            foreach (PipeLabConnectionDto edge in before) if (!edges.Contains(edge)) drop.removed.Add(edge);
            return drop;
        }

        private static bool Ends(List<PipeLabPlacedPart> parts, PipeLabConnectionDto edge, out Vector3 a, out Vector3 outA, out Vector3 b, out Vector3 outB)
        {
            a = outA = b = outB = Vector3.zero;
            if (edge == null) return false;
            PipeLabPlacedPart from = Find(parts, edge.from_component), to = Find(parts, edge.to_component);
            PipeLabPortDto fromPort = PortOf(from, edge.from_port), toPort = PortOf(to, edge.to_port);
            if (fromPort == null || toPort == null) return false;
            a = World(from, fromPort);
            outA = Outward(from, fromPort);
            b = World(to, toPort);
            outB = Outward(to, toPort);
            return true;
        }

        public static bool IsSealed(List<PipeLabPlacedPart> parts, PipeLabConnectionDto edge) =>
            Ends(parts, edge, out Vector3 a, out Vector3 outA, out Vector3 b, out Vector3 outB) && PipeLabJoints.IsSealed(a, outA, b, outB);

        private static PipeLabPlacedPart Find(List<PipeLabPlacedPart> parts, string id)
        {
            foreach (PipeLabPlacedPart part in parts) if (part.Id == id) return part;
            return null;
        }

        // The first match, as on the server.
        private static PipeLabPortDto PortOf(PipeLabPlacedPart part, string id)
        {
            if (part?.dto.ports == null) return null;
            foreach (PipeLabPortDto port in part.dto.ports) if (port != null && port.id == id) return port;
            return null;
        }

        private static Vector3 World(PipeLabPlacedPart part, PipeLabPortDto port) =>
            part.position + part.rotation * PipeLabCoordinates.ToUnity(port.position);

        private static Vector3 Outward(PipeLabPlacedPart part, PipeLabPortDto port) =>
            part.rotation * PipeLabJoints.LocalDirection(part.dto.type, port);

        private static bool IsUsable(PipeLabPlacedPart part, PipeLabPortDto port) =>
            port?.position != null && port.position.Length >= 3 && PipeLabJoints.IsConnectable(part.dto.type, port.id);

        private static PipeLabPortDto ElbowPort(string id, float x, float z) => new PipeLabPortDto
        {
            id = id, direction = "bidirectional", position = new[] { x, 0f, z },
            vector = new[] { x < 0f ? -1f : 0f, 0f, z < 0f ? -1f : 0f }, diameter = 0.25f
        };
    }
}
