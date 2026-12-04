using YamlDotNet.RepresentationModel;

<<<<<<< HEAD
using YamlScalar = YamlDotNet.RepresentationModel.YamlScalarNode;
    =======
>>>>>>> feat / DN - xxxx - ibp - api - integration

namespace UvA.Workflow.WorkflowModel.Conditions;

/// <summary>
/// Rewrites legacy <c>logical: { operator, children }</c> condition YAML to <c>and</c>/<c>or</c>
/// for sidetrack IBP config until security-config migrates off the wrapper.
/// </summary>
internal static class LogicalConditionYamlCompatibility
{
    public static string Rewrite(string yaml)
    {
        if (!yaml.Contains("logical:", StringComparison.Ordinal))
            return yaml;

        var stream = new YamlStream();
        stream.Load(new StringReader(yaml));
        foreach (var document in stream)
            RewriteNode(document.RootNode);

        using var writer = new StringWriter();
        stream.Save(writer, assignAnchors: false);
        return writer.ToString();
    }

    private static void RewriteNode(YamlNode node)
    {
        switch (node)
        {
            case YamlMappingNode map:
                ReplaceLogicalWrapper(map);
                foreach (var child in map.Children.Values)
                    RewriteNode(child);
                break;
            case YamlSequenceNode sequence:
                foreach (var child in sequence.Children)
                    RewriteNode(child);
                break;
        }
    }

    private static void ReplaceLogicalWrapper(YamlMappingNode map)
    {
        <<<<<<< HEAD
        var logicalKey = map.Children.Keys.OfType<YamlScalar>().FirstOrDefault(key => key.Value == "logical");
        if (logicalKey == null || map.Children[logicalKey] is not YamlMappingNode logical)
            return;

        var operatorKey = logical.Children.Keys.OfType<YamlScalar>().FirstOrDefault(key => key.Value == "operator");
        var childrenKey = logical.Children.Keys.OfType<YamlScalar>().FirstOrDefault(key => key.Value == "children");
        if (operatorKey == null || childrenKey == null)
            return;

        var op = ((YamlScalar)logical.Children[operatorKey]).Value;
            ====== =
        var logicalKey = map.Children.Keys.OfType<Scalar>().FirstOrDefault(key => key.Value == "logical");
        if (logicalKey == null || map.Children[logicalKey] is not YamlMappingNode logical)
            return;

        var operatorKey = logical.Children.Keys.OfType<Scalar>().FirstOrDefault(key => key.Value == "operator");
        var childrenKey = logical.Children.Keys.OfType<Scalar>().FirstOrDefault(key => key.Value == "children");
        if (operatorKey == null || childrenKey == null)
            return;

        var op = ((Scalar)logical.Children[operatorKey]).Value;
            >>>>>>> feat / DN - xxxx - ibp - api - integration
        var targetKey = op.Equals("And", StringComparison.OrdinalIgnoreCase) ? "and" : "or";
        var children = logical.Children[childrenKey];

        map.Children.Remove(logicalKey);
            <<<<<<< HEAD
        map.Children.Add(new YamlScalar(targetKey), children);
            ====== =
        map.Children.Add(new Scalar(targetKey), children);
            >>>>>>> feat / DN - xxxx - ibp - api - integration
    }
}