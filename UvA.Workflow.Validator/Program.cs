using UvA.Workflow.WorkflowModel;

var configDir = args.Length > 0 ? args[0] : ".";
var fullPath = Path.GetFullPath(configDir);
Console.WriteLine($"Validating workflow config at: {fullPath}");

if (!Directory.Exists(fullPath))
{
    Console.Error.WriteLine($"Config directory not found: {fullPath}");
    return 1;
}

try
{
    var parser = new ModelParser(new FileSystemProvider(fullPath));
    if (parser.TemplateErrors.Count > 0)
    {
        foreach (var error in parser.TemplateErrors)
            Console.Error.WriteLine(error);
        return 1;
    }

    Console.WriteLine("Config is valid.");
    return 0;
}
catch (Exception e)
{
    Console.Error.WriteLine($"Config validation FAILED: {e.Message}");
    return 1;
}