using YamlDotNet.Core;
using YamlDotNet.Serialization;

namespace UvA.Workflow.WorkflowModel;

internal sealed class DeclaredKeysTypeInspector(ITypeInspector inner) : ITypeInspector
{
    public IPropertyDescriptor GetProperty(Type type, object? container, string name, bool ignoreUnmatched,
        bool caseInsensitivePropertyMatching)
    {
        var property = inner.GetProperty(type, container, name, ignoreUnmatched, caseInsensitivePropertyMatching);
        return property != null && typeof(IDeclaredKeys).IsAssignableFrom(type)
            ? new DeclaredKeyDescriptor(property, name)
            : property!;
    }

    public IEnumerable<IPropertyDescriptor> GetProperties(Type type, object? container) =>
        inner.GetProperties(type, container);

    public string GetEnumName(Type enumType, string name) => inner.GetEnumName(enumType, name);
    public string GetEnumValue(object enumValue) => inner.GetEnumValue(enumValue);

    private sealed class DeclaredKeyDescriptor(IPropertyDescriptor inner, string key) : IPropertyDescriptor
    {
        public string Name => inner.Name;
        public bool AllowNulls => inner.AllowNulls;
        public bool CanWrite => inner.CanWrite;
        public Type Type => inner.Type;

        public Type? TypeOverride
        {
            get => inner.TypeOverride;
            set => inner.TypeOverride = value;
        }

        public int Order
        {
            get => inner.Order;
            set => inner.Order = value;
        }

        public ScalarStyle ScalarStyle
        {
            get => inner.ScalarStyle;
            set => inner.ScalarStyle = value;
        }

        public bool Required => inner.Required;
        public Type? ConverterType => inner.ConverterType;

        public T? GetCustomAttribute<T>() where T : Attribute => inner.GetCustomAttribute<T>();
        public IObjectDescriptor Read(object target) => inner.Read(target);

        public void Write(object target, object? value)
        {
            inner.Write(target, value);
            ((IDeclaredKeys)target).DeclaredKeys.Add(key);
        }
    }
}