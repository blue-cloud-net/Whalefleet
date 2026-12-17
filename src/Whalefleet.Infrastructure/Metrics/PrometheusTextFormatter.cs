using System.Globalization;
using System.Text;

using Whalefleet.Application.Abstractions.Metrics;

namespace Whalefleet.Infrastructure.Metrics;

/// <summary>
/// Prometheus 文本格式（version 0.0.4）渲染器。
/// </summary>
/// <remarks>
/// <para><b>格式要点</b>：每个指标名先输出一次 <c># HELP</c> 与 <c># TYPE</c>，随后是样本行
/// <c>name{标签="值"} 值</c>；<b>没有标签时不能输出空花括号</b>（<c>name{} 1</c> 不是合法样本行）。</para>
/// <para><b>浮点必须用不变文化</b>：小数点写成逗号会让采集端解析失败，而且这类失败<b>不报错</b>
/// （表现为「目标 UP 但一条样本都没有」）。</para>
/// </remarks>
public static class PrometheusTextFormatter
{
    /// <summary>
    /// 渲染快照。
    /// </summary>
    /// <param name="samples">样本快照（须按指标名稳定排序）。</param>
    /// <returns>Prometheus 文本格式正文（末尾带换行）。</returns>
    public static string Format(IReadOnlyList<MetricSample> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);

        if (samples.Count == 0)
        {
            return String.Empty;
        }

        StringBuilder builder = new();
        string? currentName = null;

        foreach (MetricSample sample in samples)
        {
            if (!String.Equals(currentName, sample.Name, StringComparison.Ordinal))
            {
                currentName = sample.Name;
                MetricDefinition definition = MetricNames.Resolve(sample.Name);

                builder.Append("# HELP ")
                    .Append(sample.Name)
                    .Append(' ')
                    .Append(definition.Help)
                    .Append('\n');

                builder.Append("# TYPE ")
                    .Append(sample.Name)
                    .Append(' ')
                    .Append(FormatType(definition.Type))
                    .Append('\n');
            }

            builder.Append(sample.Name);
            builder.Append(sample.Suffix ?? String.Empty);

            AppendLabels(builder, sample);

            builder.Append(' ')
                .Append(sample.Value.ToString("R", CultureInfo.InvariantCulture))
                .Append('\n');
        }

        return builder.ToString();
    }

    private static void AppendLabels(StringBuilder builder, MetricSample sample)
    {
        if (sample.LabelNames.Count == 0)
        {
            return;
        }

        builder.Append('{');

        for (int i = 0; i < sample.LabelNames.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            builder.Append(sample.LabelNames[i])
                .Append("=\"")
                .Append(MetricLabels.EscapeValue(sample.LabelValues[i]))
                .Append('"');
        }

        builder.Append('}');
    }

    private static string FormatType(MetricType type) => type switch
    {
        MetricType.Counter => "counter",
        MetricType.Gauge => "gauge",
        MetricType.Histogram => "histogram",
        _ => "untyped",
    };
}
