using System.Reflection;
using System.Text.Json.Nodes;
using DigitalVault.BLL.DTOs.Common;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace DigitalVault.API.Swagger;

/// <summary>Applies the BLL documentation attributes (<see cref="ApiValuesAttribute"/>, <see cref="ApiStringAttribute"/>) to body/form fields.</summary>
public sealed class ApiDocsSchemaFilter : ISchemaFilter
{
    public void Apply(IOpenApiSchema schema, SchemaFilterContext context)
        => ApiDocsAttributes.Apply(schema, context.MemberInfo ?? (ICustomAttributeProvider?)context.ParameterInfo);
}

/// <summary>The same for query-string fields (for example the vault status filter).</summary>
public sealed class ApiDocsParameterFilter : IParameterFilter
{
    public void Apply(IOpenApiParameter parameter, ParameterFilterContext context)
        => ApiDocsAttributes.Apply(parameter.Schema, context.PropertyInfo ?? (ICustomAttributeProvider?)context.ParameterInfo);
}

internal static class ApiDocsAttributes
{
    public static void Apply(IOpenApiSchema? schema, ICustomAttributeProvider? member)
    {
        if (schema is not OpenApiSchema target || member is null)
        {
            return;
        }

        var values = member.GetCustomAttributes(typeof(ApiValuesAttribute), true).OfType<ApiValuesAttribute>().FirstOrDefault();
        if (values is not null)
        {
            // Arrays (roles) carry the enum on their items.
            var holder = target.Type?.HasFlag(JsonSchemaType.Array) == true && target.Items is OpenApiSchema items ? items : target;
            var list = values.Values.Select(v => (JsonNode)JsonValue.Create(v)!).ToList();
            if (holder.Type?.HasFlag(JsonSchemaType.Null) == true)
            {
                list.Add(JsonNullSentinel.JsonNull); // a nullable field may also be null
            }

            holder.Enum = list;
        }

        var text = member.GetCustomAttributes(typeof(ApiStringAttribute), true).OfType<ApiStringAttribute>().FirstOrDefault();
        if (text is not null)
        {
            target.MaxLength = text.MaxLength;
            if (text.MinLength > 0)
            {
                target.MinLength = text.MinLength;
            }

            if (!string.IsNullOrEmpty(text.Description))
            {
                target.Description = string.IsNullOrEmpty(target.Description) ? text.Description : $"{target.Description} {text.Description}";
            }
        }
    }
}
