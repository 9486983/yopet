using System.Globalization;
using System.Reflection;
using System.Runtime.ExceptionServices;
using yopet.Sdk;

namespace yopet.Services.PluginHosting;

/// <summary>
/// 声明式动作扫描器 —— 把插件里标注 <see cref="McpActionAttribute"/> 的方法自动包装成
/// <see cref="PluginAction"/>（Target=Api），实现「加 Attribute 即暴露 MCP，无需额外注册函数」。
/// 反射仅在插件初始化时执行一次；参数类型/默认值自动生成 schema。
/// </summary>
internal static class AttributedActionScanner
{
    public static IReadOnlyList<PluginAction> Discover(object plugin)
    {
        var type = plugin.GetType();
        var pluginId = type.Assembly.GetName().Name ?? type.Name;
        var actions = new List<PluginAction>();

        foreach (var method in type.GetMethods(
                     BindingFlags.Public | BindingFlags.NonPublic |
                     BindingFlags.Instance | BindingFlags.Static))
        {
            var attribute = method.GetCustomAttribute<McpActionAttribute>(inherit: true);
            if (attribute is null || method.ContainsGenericParameters)
                continue;

            var key = string.IsNullOrWhiteSpace(attribute.Key) ? method.Name : attribute.Key.Trim();
            var name = string.IsNullOrWhiteSpace(attribute.Name) ? key : attribute.Name.Trim();
            var parameters = method.GetParameters();

            actions.Add(new PluginAction
            {
                Key = key,
                Name = name,
                Description = attribute.Description,
                Emoji = attribute.Emoji,
                Target = ActionTarget.Api,
                PluginId = pluginId,
                Parameters = parameters.Select(BuildParameterDescriptor).ToArray(),
                InvokeCallback = arguments => InvokeAsync(plugin, method, parameters, arguments),
            });
        }

        return actions;
    }

    private static PluginActionParameter BuildParameterDescriptor(ParameterInfo parameter)
    {
        var type = Nullable.GetUnderlyingType(parameter.ParameterType) ?? parameter.ParameterType;
        var description = parameter.GetCustomAttribute<McpParameterAttribute>(inherit: false)?.Description ?? "";
        var required = !parameter.HasDefaultValue
                       && Nullable.GetUnderlyingType(parameter.ParameterType) is null
                       && type != typeof(CancellationToken);
        var defaultValue = parameter.HasDefaultValue
            ? Convert.ToString(parameter.DefaultValue, CultureInfo.InvariantCulture)
            : null;

        return new PluginActionParameter(
            parameter.Name ?? $"arg{parameter.Position}",
            ToJsonType(type),
            description,
            required,
            defaultValue);
    }

    private static string ToJsonType(Type type)
    {
        if (type == typeof(bool)) return "boolean";
        if (type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort)
            || type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong))
            return "integer";
        if (type == typeof(float) || type == typeof(double) || type == typeof(decimal))
            return "number";
        if (type.IsArray) return "array";
        return "string";
    }

    private static async Task<string?> InvokeAsync(
        object plugin, MethodInfo method, ParameterInfo[] parameters,
        IReadOnlyDictionary<string, string?> arguments)
    {
        var values = new object?[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            var parameter = parameters[i];
            if (parameter.ParameterType == typeof(CancellationToken))
            {
                values[i] = CancellationToken.None;
                continue;
            }

            var parameterName = parameter.Name ?? "";
            if (arguments.TryGetValue(parameterName, out var raw) && raw is not null)
            {
                values[i] = ConvertValue(raw, parameter.ParameterType, parameterName);
            }
            else if (parameter.HasDefaultValue)
            {
                values[i] = parameter.DefaultValue;
            }
            else if (Nullable.GetUnderlyingType(parameter.ParameterType) is not null
                     || !parameter.ParameterType.IsValueType)
            {
                values[i] = null;
            }
            else
            {
                throw new InvalidOperationException($"缺少必填参数 '{parameterName}'");
            }
        }

        object? result;
        try
        {
            result = method.Invoke(method.IsStatic ? null : plugin, values);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }

        switch (result)
        {
            case Task<string?> textTask:
                return await textTask.ConfigureAwait(false);
            case Task task:
                await task.ConfigureAwait(false);
                return null;
            case ValueTask<string?> textValueTask:
                return await textValueTask.ConfigureAwait(false);
            case ValueTask valueTask:
                await valueTask.ConfigureAwait(false);
                return null;
            case string text:
                return text;
            case null:
                return null;
            default:
                return Convert.ToString(result, CultureInfo.InvariantCulture);
        }
    }

    private static object? ConvertValue(string raw, Type targetType, string parameterName)
    {
        var type = Nullable.GetUnderlyingType(targetType) ?? targetType;
        try
        {
            if (type == typeof(string)) return raw;
            if (type == typeof(bool))
            {
                if (bool.TryParse(raw, out var boolValue)) return boolValue;
                if (raw is "1" or "0") return raw == "1";
                throw new FormatException();
            }
            if (type.IsEnum) return Enum.Parse(type, raw, ignoreCase: true);
            if (type == typeof(Guid)) return Guid.Parse(raw);
            if (type == typeof(string[]))
            {
                var trimmed = raw.Trim();
                if (trimmed.StartsWith('['))
                    return System.Text.Json.JsonSerializer.Deserialize<string[]>(trimmed) ?? [];
                return trimmed.Split(['\n', '\r', ';', '|'],
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            }
            return Convert.ChangeType(raw, type, CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException
                                       or ArgumentException)
        {
            throw new InvalidOperationException(
                $"参数 '{parameterName}' 的值 '{raw}' 无法转换为 {type.Name}", ex);
        }
    }
}
