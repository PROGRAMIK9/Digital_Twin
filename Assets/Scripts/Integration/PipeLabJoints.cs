using UnityEngine;

namespace PipeLab.Integration
{
    /// <summary>
    /// The one rule for whether two joined ports really hold water. The server (backend/app/simulation.py) and the
    /// website (src/domain/placement.ts) use the same numbers, so keep all three in step.
    /// Poses are Unity-space project units, or anything that differs from them only by a move.
    /// </summary>
    public static class PipeLabJoints
    {
        /// <summary>Furthest apart two sealed ports may be, in project units.</summary>
        public const float MaxGap = 0.2f;
        /// <summary>Largest dot product of the two outward directions: they must point at each other.</summary>
        public const float FacingLimit = -0.9f;
        // The server compares doubles; this only absorbs single-precision rounding.
        private const float Rounding = 0.00001f;

        public static bool IsSealed(Vector3 positionA, Vector3 directionA, Vector3 positionB, Vector3 directionB) =>
            Vector3.Distance(positionA, positionB) <= MaxGap + Rounding &&
            Vector3.Dot(directionA, directionB) <= FacingLimit + Rounding;

        public static bool IsSealed(PipeLabComponentDto a, string portA, PipeLabComponentDto b, string portB) =>
            TryGetPort(a, portA, out Vector3 positionA, out Vector3 directionA) &&
            TryGetPort(b, portB, out Vector3 positionB, out Vector3 directionB) &&
            IsSealed(positionA, directionA, positionB, directionB);

        public static bool IsSealed(PipeLabProjectSnapshot project, PipeLabConnectionDto connection) =>
            connection != null && IsSealed(Find(project, connection.from_component), connection.from_port,
                Find(project, connection.to_component), connection.to_port);

        /// <summary>Position and outward direction of a port, in project units.</summary>
        public static bool TryGetPort(PipeLabComponentDto component, string portId, out Vector3 position, out Vector3 direction)
        {
            position = direction = Vector3.zero;
            if (component?.ports == null || component.position == null) return false;
            foreach (PipeLabPortDto port in component.ports)
            {
                if (port == null || port.id != portId) continue;
                Quaternion rotation = PipeLabCoordinates.ToUnityRotation(component.rotation, component.rotation3);
                position = PipeLabCoordinates.ToUnity(component.position) + rotation * PipeLabCoordinates.ToUnity(port.position);
                direction = rotation * LocalDirection(component.type, port);
                return true;
            }
            return false;
        }

        /// <summary>Outward direction of a port in the part's local Unity space.</summary>
        public static Vector3 LocalDirection(string type, PipeLabPortDto port)
        {
            // A tank's nozzle opens upwards; the vectors stored for it are unreliable.
            if (type == "tank") return Vector3.up;
            Vector3 direction = PipeLabCoordinates.ToUnity(port.vector);
            if (direction.sqrMagnitude < 1e-6f) direction = PipeLabCoordinates.ToUnity(port.position);
            return direction.sqrMagnitude < 1e-6f ? Vector3.right : direction.normalized;
        }

        /// <summary>Water leaves a tap at its outlet, so nothing may be joined there.</summary>
        public static bool IsConnectable(string type, string portId) => !(type == "tap" && portId == "outlet");

        public static PipeLabComponentDto Find(PipeLabProjectSnapshot project, string id)
        {
            if (project?.components == null || id == null) return null;
            foreach (PipeLabComponentDto component in project.components)
                if (component != null && component.id == id) return component;
            return null;
        }
    }
}
