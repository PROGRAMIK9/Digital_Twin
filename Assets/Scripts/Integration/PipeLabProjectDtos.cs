using System;

namespace PipeLab.Integration
{
    [Serializable]
    public sealed class PipeLabProjectSnapshot
    {
        public string id;
        public string name;
        public float source_pressure;
        public PipeLabComponentDto[] components;
        public PipeLabConnectionDto[] connections;
    }

    [Serializable]
    public sealed class PipeLabProjectList
    {
        public PipeLabProjectListItem[] projects;
    }

    [Serializable]
    public sealed class PipeLabProjectListItem
    {
        public string id;
        public string name;
    }

    [Serializable]
    public sealed class PipeLabSimulationResponse
    {
        public PipeLabComponentDto[] components;
        public PipeLabDiagnosticDto diagnostic;
        /// <summary>Only in broadcasts: readings were refreshed without starting the simulation.</summary>
        public bool preview;
        public float source_pressure;
    }

    [Serializable]
    public sealed class PipeLabDiagnosticDto
    {
        public string message;
        public string recommendation;
    }

    /// <summary>First pass over a socket event; the payload is parsed only for types that need it.</summary>
    [Serializable]
    public sealed class PipeLabEventHeader
    {
        public string type;
        public string project_id;
    }

    [Serializable]
    public sealed class PipeLabSimulationEvent
    {
        public PipeLabSimulationResponse payload;
    }

    /// <summary>Extra values the website keeps in the component's properties bag.</summary>
    [Serializable]
    public sealed class PipeLabComponentPropertiesDto
    {
        public float[] rotation3;
        public string fluid;
        public float ageDays;
        public float health;
        public float lifeDays;
    }

    [Serializable]
    public sealed class PipeLabComponentCreateDto
    {
        public string id;
        public string type;
        public string name;
        public float[] position;
        public float rotation;
        public string material;
        public float diameter;
        public float length;
        public float max_pressure;
        public float pressure_loss;
        public float flow_resistance;
        public bool open;
        public float opening;
        public PipeLabPortDto[] ports;
        public PipeLabComponentPropertiesDto properties;
    }

    [Serializable]
    public sealed class PipeLabComponentDto
    {
        public string id;
        public string type;
        public string name;
        public float[] position;
        public float rotation;
        public float[] rotation3;
        public string material;
        public float diameter;
        public float length;
        public float max_pressure;
        public float pressure_loss;
        public float flow_resistance;
        public bool open;
        public float opening;
        public PipeLabPortDto[] ports;
        public float pressure;
        public float flow;
        public string status;
        /// <summary>Failed for good: stays set at any pressure until the part is replaced or the simulation is stopped.</summary>
        public bool burst;
    }

    [Serializable]
    public sealed class PipeLabPortDto
    {
        public string id;
        public string direction;
        public float[] position;
        public float[] vector;
        public float diameter;
    }

    [Serializable]
    public sealed class PipeLabConnectionDto
    {
        public string id;
        public string from_component;
        public string from_port;
        public string to_component;
        public string to_port;
    }

    [Serializable]
    public sealed class PipeLabConnectionCreateDto
    {
        public string id;
        public string from_component;
        public string from_port;
        public string to_component;
        public string to_port;
    }

}
