using System;
using Cora.Scenario;

/// <summary>
/// Turns a scenario package into an in-memory <see cref="MapConfig"/>, so MapConfigApplier paints
/// a scenario map the way it paints an instructor map (Phase 2, decision 2). The layer rules live
/// in <see cref="ScenarioMapLayers"/>, where they are tested. The config has no objects: before
/// Phase 4 a scenario map shows terrain, river, roads and bridges only.
/// </summary>
public static class ScenarioMapConfig
{
    public static MapConfig Build(ScenarioData data, out ScenarioMapLayers layers)
    {
        layers = ScenarioMapLayers.Build(data);

        var cfg = new MapConfig();
        cfg.Initialize(layers.Width, layers.Height);
        Array.Copy(layers.Land, cfg.landLayer, layers.Land.Length);
        Array.Copy(layers.River, cfg.riverLayer, layers.River.Length);
        Array.Copy(layers.Road, cfg.roadLayer, layers.Road.Length);
        Array.Copy(layers.Blocking, cfg.blockingLayer, layers.Blocking.Length);
        cfg.timestamp = $"scenario {data.Id}";
        return cfg;
    }
}
