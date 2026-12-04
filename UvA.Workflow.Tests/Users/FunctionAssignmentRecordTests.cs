using MongoDB.Bson;
using UvA.Workflow.Users;
using UvA.Workflow.WorkflowInstances;

namespace UvA.Workflow.Tests.Users;

public class FunctionAssignmentRecordTests
{
    [Fact]
    public void Parse_MissingStatus_IsNotActive()
    {
        var instance = new WorkflowInstance
        {
            Id = "fa-1",
            WorkflowDefinition = FunctionAssignmentNames.WorkflowDefinition,
            Properties = new Dictionary<string, BsonValue>
            {
                [FunctionAssignmentNames.Function] = "CISO"
            }
        };

        var record = FunctionAssignmentParser.Parse(instance);

        Assert.False(record.IsActive);
        Assert.False(record.IsRevoked);
    }

    [Fact]
    public void SameGrantAs_DpoUvAAndDpoHvA_AreDifferentGrants()
    {
        var uva = Row("DPO", institution: "uva-id");
        var hva = Row("DPO", institution: "hva-id");

        Assert.False(uva.SameGrantAs(hva));
    }

    [Fact]
    public void SameGrantAs_IsoOnCrossingUnit_DifferentInstitutions_AreDifferentGrants()
    {
        var uva = Row("ISO", institution: "uva-id", orgUnit: "icts");
        var hva = Row("ISO", institution: "hva-id", orgUnit: "icts");

        Assert.False(uva.SameGrantAs(hva));
    }

    [Fact]
    public void SameGrantAs_IsoOnFaculty_SameInstitutionAndUnit_IsTheSameGrant()
    {
        var first = Row("ISO", institution: "uva-id", orgUnit: "fnwi");
        var second = Row("ISO", institution: "uva-id", orgUnit: "fnwi", id: "fa-2");

        Assert.True(first.SameGrantAs(second));
    }

    [Fact]
    public void SameGrantAs_IsoUvAOffice_IsDistinctFromFacultyIso()
    {
        var office = Row("ISO", institution: "uva-id");
        var faculty = Row("ISO", institution: "uva-id", orgUnit: "fnwi");

        Assert.False(office.SameGrantAs(faculty));
    }

    private static FunctionAssignmentRecord Row(string function, string? institution = null, string? orgUnit = null,
        string id = "fa-1") =>
        new(id, "alice", "id", null, function, institution, orgUnit, FunctionAssignmentNames.Active);
}