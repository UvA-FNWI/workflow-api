using YamlDotNet.Serialization.Callbacks;

namespace UvA.Workflow.WorkflowModel;

internal sealed class LegacyCurrentStepColumn : Column
{
    [JsonIgnore] public bool CurrentStep { get; set; }

    [OnDeserialized]
    private void ApplyCurrentStep()
    {
        if (CurrentStep)
            Type = ColumnType.CurrentStep;
    }
}