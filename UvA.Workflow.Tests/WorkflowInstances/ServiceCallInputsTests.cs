using UvA.Workflow.Tools;
using UvA.Workflow.Users;
using UvA.Workflow.WorkflowInstances.ServiceCalls;

namespace UvA.Workflow.Tests.WorkflowInstances;

public class ServiceCallInputsTests
{
    [Fact]
    public void Resolve_ScopesCurrentUserToServiceInputs()
    {
        var inputs = new ServiceCallInputs(new Dictionary<string, string>
        {
            ["recipient"] = "CurrentUser",
            ["username"] = "CurrentUser.UserName"
        });
        var stored = new InstanceUser { UserName = "stored" };
        var context = new ObjectContext(new Dictionary<Lookup, object?> { ["CurrentUser"] = stored });
        var user = new User { UserName = "submitter" };

        var (requestContext, missingInputs) = inputs.Resolve(context, user);

        Assert.Empty(missingInputs);
        Assert.Equal("submitter", Assert.IsType<InstanceUser>(requestContext.Get("recipient")).UserName);
        Assert.Equal("submitter", requestContext.Get("username"));
        Assert.Same(stored, context.Get("CurrentUser"));
    }

    [Fact]
    public void Resolve_PreservesLiteralInputs()
    {
        var inputs = new ServiceCallInputs(new Dictionary<string, string>
        {
            ["grade"] = "9",
            ["passed"] = "true",
            ["comment"] = "=great"
        });
        var context = new ObjectContext(new Dictionary<Lookup, object?>());

        var (requestContext, missingInputs) = inputs.Resolve(context, new User());

        Assert.Empty(missingInputs);
        Assert.Equal(9, requestContext.Get("grade"));
        Assert.Equal(true, requestContext.Get("passed"));
        Assert.Equal("great", requestContext.Get("comment"));
    }

    [Fact]
    public void Resolve_AcceptsFallbacksForMissingReferences()
    {
        var inputs = new ServiceCallInputs(new Dictionary<string, string>
        {
            ["email"] = "coalesce(Contact.Email, =)",
            ["recipient"] = "if(Contact, Contact.Email, =team)"
        });
        var context = new ObjectContext(new Dictionary<Lookup, object?>());

        var (requestContext, missingInputs) = inputs.Resolve(context, new User());

        Assert.Empty(missingInputs);
        Assert.Equal("", requestContext.Get("email"));
        Assert.Equal("team", requestContext.Get("recipient"));
    }

    [Fact]
    public void Resolve_ReportsOnlyNullResults()
    {
        var inputs = new ServiceCallInputs(new Dictionary<string, string>
        {
            ["grade"] = "FinalGrade",
            ["score"] = "toInt(Score)",
            ["fallback"] = "9",
            ["deadline"] = "addDays(StartDate, 1)"
        });
        var context = new ObjectContext(new Dictionary<Lookup, object?>
        {
            ["StartDate"] = new DateTime(2026, 4, 8),
            ["Score"] = "invalid"
        });

        var (_, missingInputs) = inputs.Resolve(context, new User());

        Assert.Equal(["grade<-FinalGrade", "score"], missingInputs);
    }

    [Fact]
    public void Lookups_AreDistinctAcrossInputs()
    {
        var inputs = new ServiceCallInputs(new Dictionary<string, string>
        {
            ["deadline"] = "addDays(StartDate, 1)",
            ["reminder"] = "addDays(StartDate, 2)"
        });

        Assert.Equal(["StartDate"], inputs.Lookups.Select(lookup => lookup.ToString()));
    }
}