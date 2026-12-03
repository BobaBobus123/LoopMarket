namespace TradeStorm.Api;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, Inherited = true)]
internal sealed class ApiAuthorizationDocumentationAttribute(string value) : Attribute
{
    public string Value { get; } = value;
}
