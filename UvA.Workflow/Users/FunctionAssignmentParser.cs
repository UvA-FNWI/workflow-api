using MongoDB.Bson.Serialization;

namespace UvA.Workflow.Users;

public static class FunctionAssignmentParser
{
    public static FunctionAssignmentRecord Parse(WorkflowInstance instance)
    {
        var personDoc = instance.GetProperty(FunctionAssignmentNames.Person) as BsonDocument;
        InstanceUser? person = null;
        if (personDoc != null)
        {
            try
            {
                person = BsonSerializer.Deserialize<InstanceUser>(personDoc);
            }
            catch (Exception)
            {
                person = null;
            }
        }

        return new FunctionAssignmentRecord(
            instance.Id,
            person?.UserName,
            person?.Id,
            person,
            ReadString(instance, FunctionAssignmentNames.Function),
            ReadString(instance, FunctionAssignmentNames.Institution),
            ReadString(instance, FunctionAssignmentNames.OrgUnit),
            ReadString(instance, FunctionAssignmentNames.Status) ?? "");
    }

    private static string? ReadString(WorkflowInstance instance, string property)
    {
        var value = instance.GetProperty(property);
        if (value == null || value.IsBsonNull)
            return null;
        return value.IsString ? value.AsString : value.ToString();
    }
}