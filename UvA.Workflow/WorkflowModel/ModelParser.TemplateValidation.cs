using Serilog;
using UvA.Workflow.Expressions;
using UvA.Workflow.WorkflowModel.Conditions;

namespace UvA.Workflow.WorkflowModel;

public partial class ModelParser
{
    private readonly List<string> _templateErrors = [];

    /// <summary>Template diagnostics for config authors. Display errors do not prevent loading a workflow.</summary>
    public IReadOnlyList<string> TemplateErrors => _templateErrors;

    private void CheckTemplate(string? source, string path) => CheckTemplate(Template.Create(source), path);

    private void CheckTemplate(Expression? expression, string path)
    {
        if (expression == null) return;
        foreach (var error in expression.TemplateErrors)
        {
            _templateErrors.Add($"{path}: {error}");
            Log.Warning("{Path}: {TemplateError}", path, error);
        }
    }

    private void CheckTemplate(BilingualTemplate? template, string path)
    {
        if (template == null) return;
        CheckTemplate(template.En, $"{path}.en");
        CheckTemplate(template.Nl, $"{path}.nl");
    }

    private void ValidateTemplates(WorkflowDefinition definition)
    {
        var root = definition.Name;
        CheckTemplate(definition.InstanceTitleTemplate, $"{root}.instanceTitle");
        if (definition.StopWhen != null)
            CheckStopWhen(definition.StopWhen, $"{root}.stopWhen");

        CheckFields(definition.Fields, $"{root}.fields");
        foreach (var screen in definition.Screens)
            CheckFields(screen.Columns, $"{root}.screens.{screen.Name}.columns");
        foreach (var card in definition.InfoCards.Where(card => card.Enabled))
        {
            var path = $"{root}.infoCards.{card.Name}";
            CheckTemplate(card.TitleTemplate, $"{path}.title");
            CheckFields(card.Fields, $"{path}.fields");
            foreach (var item in card.Items)
                CheckTemplate(item.UrlTemplate, $"{path}.items.{item.Name}.url");
        }

        foreach (var step in definition.AllSteps)
        {
            var path = $"{root}.steps.{step.Name}";
            foreach (var (index, progress) in step.Progress.Index())
            {
                CheckTemplate(progress.ProgressTextTemplate, $"{path}.progress[{index}].text");
                CheckTemplate(progress.Header?.LabelTemplate, $"{path}.progress[{index}].header.label");
            }

            CheckTemplate(step.Deadline?.TextTemplate, $"{path}.deadline.text");
        }

        foreach (var form in definition.Forms)
            CheckForm(form, $"{root}.forms.{form.Name}");
        foreach (var email in definition.Emails)
            CheckMail(email, $"{root}.emails.{email.Name}");
        foreach (var action in definition.AllActions.Concat(definition.Roles.SelectMany(role => role.Actions))
                     .Distinct())
            CheckEffects(action.OnAction, $"{root}.actions.{action.Name}.onAction");
        foreach (var property in definition.Properties)
        {
            var path = $"{root}.properties.{property.Name}";
            CheckTemplate(property.DefaultExpression, $"{path}.default");
            CheckEffects(property.OnSave, $"{path}.onSave");
            if (property is FilePropertyDefinition file)
                CheckTemplate(file.PrefixTemplate, $"{path}.prefix");
        }
    }

    private void CheckStopWhen(Condition condition, string path)
    {
        CheckTemplate(condition.MessageTemplate, $"{path}.message");
        switch (condition.Part)
        {
            case CompositeCondition children:
                var operation = children is And ? "and" : "or";
                foreach (var (index, child) in children.Index())
                    CheckStopWhen(child, $"{path}.{operation}[{index}]");
                break;
            case Value comparison:
                foreach (var (name, expression) in comparison.Expressions)
                    CheckTemplate(expression, $"{path}.value.{name}");
                break;
            case DeadlineCondition deadline:
                CheckTemplate(deadline.Expression, $"{path}.deadline");
                break;
        }
    }

    private void CheckForm(Form form, string path)
    {
        CheckEffects(form.OnSave, $"{path}.onSave");
        CheckEffects(form.OnSubmit, $"{path}.onSubmit");
        CheckTemplate(form.Confirmation?.TitleTemplate, $"{path}.confirmation.title");
        CheckTemplate(form.Confirmation?.TextTemplate, $"{path}.confirmation.text");
        foreach (var page in form.Pages)
        foreach (var (index, element) in page.PageElements.Index())
        {
            var location = $"{path}.pages.{page.Name}.elements[{index}]";
            CheckTemplate(element.TextTemplate, $"{location}.text");
            CheckTemplate(element.Callout?.TitleTemplate, $"{location}.callout.title");
            CheckTemplate(element.Callout?.TextTemplate, $"{location}.callout.text");
        }
    }

    private void CheckEffects(Effect[] effects, string path)
    {
        foreach (var (index, effect) in effects.Index())
        {
            var location = $"{path}[{index}]";
            CheckTemplate(effect.Toast?.MessageTemplate, $"{location}.toast.message");
            CheckTemplate(effect.Redirect?.UrlTemplate, $"{location}.redirect.url");
            if (effect.SendMail != null)
                CheckMail(effect.SendMail, $"{location}.sendMail");
            if (effect.SendAccessMail != null)
                CheckMail(effect.SendAccessMail, $"{location}.sendAccessMail");
        }
    }

    private void CheckMail(Email email, string path)
    {
        CheckTemplate(email.SubjectTemplate, $"{path}.subject");
        CheckTemplate(email.BodyTemplate, $"{path}.body");
        foreach (var (index, button) in email.Buttons.Index())
        {
            CheckTemplate(button.LabelTemplate, $"{path}.buttons[{index}].label");
            CheckTemplate(button.UrlTemplate, $"{path}.buttons[{index}].url");
            CheckTemplate(button.IntentTemplate, $"{path}.buttons[{index}].intent");
        }

        foreach (var recipient in CollectionTools.Merge(email.To, email.Cc, email.Bcc))
            CheckTemplate(recipient, $"{path}.recipients");
    }

    private void CheckFields(IEnumerable<Field> fields, string path)
    {
        foreach (var (index, field) in fields.Index())
        {
            CheckTemplate(field.ValueTemplate, $"{path}[{index}].value");
            CheckTemplate(field.LinkTemplate, $"{path}[{index}].href");
        }
    }

    private void ValidateServiceTemplates(Service service)
    {
        var root = $"services.{service.Name}";
        CheckTemplate(service.Disabled, $"{root}.disabled");
        CheckTemplate(service.BaseUrl, $"{root}.baseUrl");
        foreach (var (header, value) in service.Headers)
            CheckTemplate(value, $"{root}.headers.{header}");
        foreach (var operation in service.Operations)
        {
            var path = $"{root}.{operation.Name}";
            CheckTemplate(operation.Url, $"{path}.url");
            CheckBody(operation.Body, $"{path}.body");
            foreach (var (field, value) in operation.SelectOne?.Match ?? [])
                CheckTemplate(value, $"{path}.selectOne.match.{field}");
            foreach (var output in operation.Outputs)
                CheckTemplate(output.Template, $"{path}.outputs.{output.Name}.template");
        }

        void CheckBody(object? body, string path)
        {
            switch (body)
            {
                case string text:
                    CheckTemplate(text, path);
                    break;
                case Dictionary<object, object> fields:
                    foreach (var (key, value) in fields)
                        CheckBody(value, $"{path}.{key}");
                    break;
                case List<object> items:
                    foreach (var (index, item) in items.Index())
                        CheckBody(item, $"{path}[{index}]");
                    break;
            }
        }
    }
}