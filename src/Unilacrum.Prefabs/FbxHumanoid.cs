using System.Globalization;
using System.Numerics;
using Unilacrum.Yaml;
using static Unilacrum.Prefabs.FbxModel;

namespace Unilacrum.Prefabs;

internal static class FbxHumanoid
{
    static string Required(YamlMapping map, string key) =>
        GetSetting(map, key) ?? throw new InvalidDataException($"Missing humanoid {key}.");

    static float Number(YamlMapping? map, string key, float fallback = 0) =>
        GetSetting(map, key) is not string text ? fallback :
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value)
            ? value : throw new InvalidDataException($"Invalid humanoid {key}.");

    static YamlMapping? Map(YamlMapping? map, string key) =>
        map?.Values(key).SingleOrDefault() as YamlMapping;

    static Vector3 Vector(YamlMapping? map, string key, float fallback = 0)
    {
        var v = Map(map, key);
        return new Vector3(Number(v, "x", fallback), Number(v, "y", fallback), Number(v, "z", fallback));
    }

    static SceneHumanBone Human(YamlMapping bone)
    {
        var limit = Map(bone, "limit");
        return new SceneHumanBone(Required(bone, "boneName"), Required(bone, "humanName"),
            GetSetting(limit, "modified") != "1", Vector(limit, "min"), Vector(limit, "max"),
            Vector(limit, "value"), Number(limit, "length"));
    }

    static SceneSkeletonBone Skeleton(YamlMapping bone) =>
        new(Required(bone, "name"), Vector(bone, "position"),
            new Quaternion(Vector(bone, "rotation"), Number(Map(bone, "rotation"), "w", 1)),
            Vector(bone, "scale", 1), GetSetting(bone, "parentName") ?? "");

    static IEnumerable<YamlMapping> Entries(YamlMapping? map, string key)
    {
        if (map?.Values(key).SingleOrDefault() is not { } value) yield break;
        if (value is not YamlSequence list) throw new InvalidDataException($"Expected humanoid {key} list.");
        foreach (var item in list.Items)
            yield return item as YamlMapping ?? throw new InvalidDataException($"Invalid humanoid {key} entry.");
    }

    internal static SceneHumanoidAvatar? Read(string name, YamlMapping importer, bool cull)
    {
        var d = Map(importer, "humanDescription");
        var human = Entries(d, "human").Select(Human).ToArray();
        if (human.Length == 0) return null;
        var skeleton = Entries(d, "skeleton").Select(Skeleton).ToArray();
        if (skeleton.Length == 0) return null;
        return new SceneHumanoidAvatar(name, human, skeleton,
            Number(d, "armTwist", .5f), Number(d, "foreArmTwist", .5f), Number(d, "upperLegTwist", .5f),
            Number(d, "legTwist", .5f), Number(d, "armStretch", .05f), Number(d, "legStretch", .05f),
            Number(d, "feetSpacing"), GetSetting(d, "hasTranslationDoF") == "1", cull);
    }
}
