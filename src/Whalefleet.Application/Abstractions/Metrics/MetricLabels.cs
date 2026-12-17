namespace Whalefleet.Application.Abstractions.Metrics;

/// <summary>
/// 一组<b>有序</b>标签（标签名 + 标签值）。
/// </summary>
/// <remarks>
/// <para><b>为什么要有序</b>：同一组标签必须永远渲染成同一串标签，否则 Prometheus 会把它当成两条不同的序列。
/// 因此这里的顺序由<b>调用方</b>决定，<b>不做</b>任何重排——重排反而会让「同一个指标用两种顺序写」变成两条序列。</para>
/// <para><b>标签名的合法性由指标登记表判定</b>（<see cref="MetricNames"/>）：同一个标签名在不同指标上允许与否不同
/// （例如 <c>operation</c> 只在数据库指标上存在），所以这里只负责「不重复、不为空」，不负责白名单。</para>
/// </remarks>
public sealed class MetricLabels : IEquatable<MetricLabels>
{
    private readonly string[] _names;
    private readonly string[] _values;
    private readonly string _key;

    private MetricLabels(string[] names, string[] values)
    {
        _names = names;
        _values = values;
        _key = BuildKey(names, values);
    }

    /// <summary>
    /// 空标签集（无任何标签）。
    /// </summary>
    public static MetricLabels Empty { get; } = new([], []);

    /// <summary>
    /// 标签名（有序）。
    /// </summary>
    public IReadOnlyList<string> Names => _names;

    /// <summary>
    /// 标签值（与 <see cref="Names"/> 一一对应）。
    /// </summary>
    public IReadOnlyList<string> Values => _values;

    /// <summary>
    /// 按标签名取值。
    /// </summary>
    /// <param name="name">标签名。</param>
    /// <returns>标签值；不存在时抛 <see cref="KeyNotFoundException"/>。</returns>
    public string this[string name]
    {
        get
        {
            for (int i = 0; i < _names.Length; i++)
            {
                if (String.Equals(_names[i], name, StringComparison.Ordinal))
                {
                    return _values[i];
                }
            }

            throw new KeyNotFoundException($"标签集中不存在标签 {name}。");
        }
    }

    /// <summary>
    /// 是否包含指定标签。
    /// </summary>
    /// <param name="name">标签名。</param>
    /// <returns>包含返回 <see langword="true"/>。</returns>
    public bool Contains(string name)
    {
        for (int i = 0; i < _names.Length; i++)
        {
            if (String.Equals(_names[i], name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 创建标签集。
    /// </summary>
    /// <param name="pairs">标签名与标签值（顺序即渲染顺序）。</param>
    /// <returns>标签集。</returns>
    /// <exception cref="ArgumentException">标签名为空、标签值为空，或标签名重复。</exception>
    public static MetricLabels Create(params (string Name, string Value)[] pairs)
    {
        ArgumentNullException.ThrowIfNull(pairs);

        string[] names = new string[pairs.Length];
        string[] values = new string[pairs.Length];

        for (int i = 0; i < pairs.Length; i++)
        {
            string name = pairs[i].Name;
            string value = pairs[i].Value;

            if (String.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("标签名不能为空。", nameof(pairs));
            }

            if (value is null)
            {
                throw new ArgumentException($"标签 {name} 的值不能为空。", nameof(pairs));
            }

            for (int j = 0; j < i; j++)
            {
                if (String.Equals(names[j], name, StringComparison.Ordinal))
                {
                    throw new ArgumentException($"标签名 {name} 重复。", nameof(pairs));
                }
            }

            names[i] = name;
            values[i] = value;
        }

        return new MetricLabels(names, values);
    }

    /// <summary>
    /// 转义标签值（Prometheus 文本格式）。
    /// </summary>
    /// <param name="value">原始标签值。</param>
    /// <returns>转义后的标签值（反斜杠、双引号、换行按 Prometheus 规范转义）。</returns>
    public static string EscapeValue(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        if (!value.Contains('\\', StringComparison.Ordinal)
            && !value.Contains('"', StringComparison.Ordinal)
            && !value.Contains('\n', StringComparison.Ordinal))
        {
            return value;
        }

        System.Text.StringBuilder builder = new(value.Length + 8);

        foreach (char c in value)
        {
            switch (c)
            {
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                default:
                    builder.Append(c);
                    break;
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// 序列身份键：<b>标签名与值</b>拼成的稳定字符串。
    /// </summary>
    /// <remarks>
    /// 标签值先转义再拼接，因此分隔符不可能出现在键里 ⇒ 不同标签集不会撞键。
    /// </remarks>
    /// <returns>序列身份键。</returns>
    public string ToKey() => _key;

    /// <summary>
    /// 判断两组标签是否等价（同名同值同序）。
    /// </summary>
    /// <param name="other">另一组标签。</param>
    /// <returns>等价返回 <see langword="true"/>。</returns>
    public bool Equals(MetricLabels? other) =>
        other is not null && String.Equals(_key, other._key, StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is MetricLabels other && this.Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(_key);

    /// <inheritdoc />
    public override string ToString() => _key;

    private static string BuildKey(string[] names, string[] values)
    {
        if (names.Length == 0)
        {
            return String.Empty;
        }

        System.Text.StringBuilder builder = new(names.Length * 24);

        for (int i = 0; i < names.Length; i++)
        {
            if (i > 0)
            {
                builder.Append('\u001f');
            }

            builder.Append(names[i]);
            builder.Append('\u001d');
            builder.Append(EscapeValue(values[i]));
        }

        return builder.ToString();
    }
}
