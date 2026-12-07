using System;
using System.Globalization;
using System.Text.Json;

namespace SkylinesLink.Deployment;

internal static partial class HistoryCheckpointV2
{
    private static void ValidateLoad(JsonElement record)
    {
        string origin = Text(record, "originInstanceId");
        var source = record.GetProperty("sourceContext");
        long sourceGeneration = Context(source, origin, false);
        var load = record.GetProperty("load");
        string physical = Text(load, "physicalTaskState"), state = Text(record, "state");
        bool applied = record.GetProperty("mayHaveApplied").GetBoolean();
        bool correlated = load.GetProperty("correlatedTargetReady").GetBoolean();
        bool historical = load.GetProperty("historicalCompletionProven").GetBoolean();
        var returnValue = load.GetProperty("loadReturnValue");
        var observation = load.GetProperty("observationContext");
        if (load.GetProperty("isObservationCurrent").GetBoolean() || historical != (state == "succeeded")) throw Corrupt();
        if ((physical == "ranToCompletion") != (returnValue.ValueKind != JsonValueKind.Null)) throw Corrupt();
        long? observedGeneration = observation.ValueKind == JsonValueKind.Null ? null : Context(observation, origin, true);
        if (Text(load, "targetMatch") != "unknown" && observedGeneration is null) throw Corrupt();
        if ((correlated || historical) && (observedGeneration is null || observedGeneration <= sourceGeneration)) throw Corrupt();
        if (historical && (!correlated || physical != "ranToCompletion" || !returnValue.GetBoolean())) throw Corrupt();
        bool valid = physical switch
        {
            "notStarted" => !applied && !correlated && !historical && (state == "failed" || state == "cancelled"),
            "unknown" => applied && !historical && state == "unknown",
            "faulted" => applied && !historical && state == "failed",
            "cancelled" => applied && !historical && state == "cancelled",
            "ranToCompletion" => applied && (returnValue.GetBoolean() ? state == (historical ? "succeeded" : "unknown") : state == "failed"),
            _ => false
        };
        if (!valid) throw Corrupt();
    }

    private static long Context(JsonElement value, string origin, bool observation)
    {
        string state = Text(value, "gameState");
        bool city = value.GetProperty("cityId").ValueKind != JsonValueKind.Null;
        string generationText = Text(value, "generation");
        if (Text(value, "instanceId") != origin ||
            !(state == "ready" || !observation && state == "menu" && !city) ||
            !long.TryParse(generationText, NumberStyles.None, CultureInfo.InvariantCulture, out long generation) || generation < 0 ||
            generation.ToString(CultureInfo.InvariantCulture) != generationText) throw Corrupt();
        return generation;
    }
}
