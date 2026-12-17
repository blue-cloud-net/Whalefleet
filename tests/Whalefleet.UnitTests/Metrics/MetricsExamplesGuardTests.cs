using System.Text.Json;
using System.Text.RegularExpressions;

using FluentAssertions;

using Whalefleet.Application.Abstractions.Metrics;

using Xunit;

namespace Whalefleet.UnitTests.Metrics;

/// <summary>
/// 外部消费工件（<c>examples/metrics</c>）的守卫测试。
/// </summary>
/// <remarks>
/// <para>守护的是<b>「指标改了，外部资产不会自动跟上」</b>这件事：
/// 指标名或标签名一旦在代码里改了，Grafana 仪表盘里的 PromQL 不会跟着改，
/// 面板只会<b>安静地变成空</b>——没有报错、没有日志、测试全绿。</para>
/// <para>所以这里把仪表盘的查询反过来对着指标登记表校一遍：
/// 仪表盘里出现的每个指标名都必须在 <see cref="MetricNames"/> 里登记过，
/// 每个标签名都必须在允许名单里（容器 ID、原始 URL 路径这类高基数标签过不了这一关）。</para>
/// </remarks>
public sealed class MetricsExamplesGuardTests
{
    /// <summary>
    /// 直方图样本在 Prometheus 侧的三个后缀（登记的是不带后缀的基名）。
    /// </summary>
    private static readonly string[] _histogramSuffixes = ["_bucket", "_sum", "_count"];

    /// <summary>
    /// PromQL 的关键字与聚合算子：它们不是指标名，也不是标签名。
    /// </summary>
    /// <remarks>
    /// <b>为什么聚合算子也要列进来</b>：<c>sum by (le) (...)</c> 里的 <c>sum</c>
    /// 后面跟的是 <c>by</c> 而不是 <c>(</c>，靠「紧跟左括号即函数名」的规则识别不出来。
    /// </remarks>
    private static readonly HashSet<string> _promQlKeywords = new(StringComparer.Ordinal)
    {
        "sum", "avg", "min", "max", "count", "group", "topk", "bottomk",
        "quantile", "stddev", "stdvar", "count_values", "limitk", "limit_ratio",
        "by", "without", "on", "ignoring", "group_left", "group_right",
        "offset", "bool", "and", "or", "unless", "le",
    };

    /// <summary>
    /// 标识符：前面不能紧跟字母、数字、下划线或小数点（否则是 <c>1e-9</c>、<c>5m</c> 的残片）。
    /// </summary>
    private static readonly Regex _identifierRegex = new(
        @"(?<![a-zA-Z0-9_.])[a-zA-Z_][a-zA-Z0-9_:]*",
        RegexOptions.Compiled);

    /// <summary>
    /// 标签匹配器里的「标签名 =」。
    /// </summary>
    private static readonly Regex _matcherLabelRegex = new(
        @"([a-zA-Z_][a-zA-Z0-9_]*)\s*[=!]=?",
        RegexOptions.Compiled);

    /// <summary>
    /// <c>by (...) / without (...)</c> 分组。
    /// </summary>
    private static readonly Regex _byGroupRegex = new(
        @"\b(?:by|without)\s*\(([^)]*)\)",
        RegexOptions.Compiled);

    private static readonly string _repositoryRoot = FindRepositoryRoot();

    private static string ExamplesDirectory => Path.Combine(_repositoryRoot, "examples", "metrics");

    private static string DashboardPath => Path.Combine(
        ExamplesDirectory, "grafana", "provisioning", "dashboards", "grafana-dashboard.json");

    /// <summary>
    /// 必须能在面板上看到的指标：少了任何一个，对应的运维判断就瞎了。
    /// </summary>
    public static TheoryData<string> RequiredMetrics => new()
    {
        "whalefleet_node_http_requests_total",
        "whalefleet_node_http_request_duration_seconds_bucket",
        "whalefleet_node_docker_calls_total",
        "whalefleet_node_docker_call_failures_total",
        "whalefleet_node_db_query_duration_seconds_bucket",
        "node_cpu_seconds_total",
        "node_memory_MemTotal_bytes",
        "node_load1",
        "node_filesystem_size_bytes",
        "node_filesystem_avail_bytes",
        "node_network_receive_bytes_total",
        "node_network_transmit_bytes_total",
        "container_memory_working_set_bytes",
        "container_cpu_usage_seconds_total",
        "container_network_receive_bytes_total",
        "container_network_transmit_bytes_total",
    };

    [Fact]
    public void Dashboard_ShouldExistAndBeStructurallyValid()
    {
        File.Exists(DashboardPath).Should().BeTrue(
            "examples/metrics/grafana/provisioning/dashboards/grafana-dashboard.json 不存在");

        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(DashboardPath));
        JsonElement root = document.RootElement;

        root.GetProperty("title").GetString().Should().NotBeNullOrWhiteSpace();
        root.GetProperty("uid").GetString().Should().NotBeNullOrWhiteSpace();
        root.GetProperty("schemaVersion").GetInt32().Should().BeGreaterThan(0);
        root.GetProperty("panels").GetArrayLength().Should().BeGreaterThanOrEqualTo(14);
    }

    [Fact]
    public void DashboardQueries_ShouldOnlyUseRegisteredMetricNames()
    {
        var unknown = new List<string>();

        foreach (string expr in DashboardExpressions())
        {
            foreach (string candidate in ExtractMetricCandidates(expr))
            {
                if (!MetricNames.IsKnownName(candidate))
                {
                    unknown.Add($"{candidate}（查询：{expr}）");
                }
            }
        }

        unknown.Should().BeEmpty("仪表盘里出现了未在 MetricNames 登记的指标名——指标改名后仪表盘不会自动跟着改");
    }

    [Fact]
    public void DashboardQueries_ShouldHaveBalancedParentheses()
    {
        var broken = new List<string>();

        foreach (string expr in DashboardExpressions())
        {
            int depth = 0;

            foreach (char c in expr)
            {
                if (c == '(')
                {
                    depth++;
                }
                else if (c == ')')
                {
                    depth--;
                }
            }

            if (depth != 0)
            {
                broken.Add($"括号不配平（净 {depth}）：{expr}");
            }
        }

        broken.Should().BeEmpty(
            "PromQL 写错时，Grafana 面板只会显示一个报错图标加一句 No data——没有编译期提示");
    }

    [Fact]
    public void DashboardQueries_ShouldOnlyUseAllowedLabelNames()
    {
        var allowed = new HashSet<string>(StringComparer.Ordinal) { "le" };

        foreach (MetricDefinition definition in MetricNames.All)
        {
            foreach (string label in definition.AllowedLabelNames)
            {
                allowed.Add(label);
            }
        }

        var violations = new List<string>();

        foreach (string expr in DashboardExpressions())
        {
            foreach (string label in ExtractLabelNames(expr))
            {
                if (!allowed.Contains(label))
                {
                    violations.Add($"{label}（查询：{expr}）");
                }
            }
        }

        violations.Should().BeEmpty("仪表盘用了未登记的标签名——高基数标签（容器 ID、原始路径）会把采集端撑爆");
    }

    [Theory]
    [MemberData(nameof(RequiredMetrics))]
    public void Dashboard_ShouldExposeExpectedMetric(string metricName)
    {
        string all = String.Join("\n", DashboardExpressions());

        all.Should().Contain(metricName, $"面板少了 {metricName}，对应的运维判断就没有依据了");
    }

    [Fact]
    public void ExamplesDirectory_ShouldShipAllConsumerArtifacts()
    {
        string[] expected =
        [
            "README.md",
            "prometheus.yml",
            "docker-compose.yml",
            Path.Combine("grafana", "provisioning", "datasources", "prometheus.yml"),
            Path.Combine("grafana", "provisioning", "dashboards", "grafana-dashboard.json"),
            Path.Combine("grafana", "provisioning", "dashboards", "whalefleet.yml"),
        ];

        foreach (string relative in expected)
        {
            File.Exists(Path.Combine(ExamplesDirectory, relative))
                .Should().BeTrue($"缺少外部消费工件：examples/metrics/{relative}");
        }
    }

    [Fact]
    public void PrometheusSample_ShouldScrapeMetricsEndpointWithBearerToken()
    {
        string content = File.ReadAllText(Path.Combine(ExamplesDirectory, "prometheus.yml"));

        content.Should().Contain("metrics_path: /metrics");
        content.Should().Contain("type: Bearer");
        content.Should().Contain("credentials:");
        content.Should().Contain("Metrics__Enabled=true");
        content.Should().Contain("Metrics__Token=");
    }

    [Fact]
    public void ComposeSample_ShouldMountDashboardIntoGrafanaProvisioningDirectory()
    {
        string content = File.ReadAllText(Path.Combine(ExamplesDirectory, "docker-compose.yml"));

        content.Should().Contain("./grafana/provisioning:/etc/grafana/provisioning:ro");
        content.Should().Contain("/etc/grafana/provisioning/dashboards");
        content.Should().NotContain("./grafana-dashboard.json:",
            "把仪表盘单独挂进只读目录下面会让容器起不来（OCI 无法在只读文件系统里建挂载点）");
    }

    [Fact]
    public void Readme_ShouldExplainHowToEnableEndpointAndRotateToken()
    {
        string content = File.ReadAllText(Path.Combine(ExamplesDirectory, "README.md"));

        content.Should().Contain("Metrics__Enabled=true");
        content.Should().Contain("Metrics__Token=");
        content.Should().Contain("401");
        content.Should().Contain("credentials_file");
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Whalefleet.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("找不到仓库根（Whalefleet.slnx），无法定位 examples/metrics。");
    }

    private static List<string> DashboardExpressions()
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(DashboardPath));

        var expressions = new List<string>();
        CollectExpressions(document.RootElement, expressions);

        expressions.Should().NotBeEmpty("仪表盘里没有任何 PromQL 查询");

        return expressions;
    }

    private static void CollectExpressions(JsonElement element, List<string> expressions)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    if (property.NameEquals("expr") && property.Value.ValueKind == JsonValueKind.String)
                    {
                        string? expr = property.Value.GetString();

                        if (!String.IsNullOrWhiteSpace(expr))
                        {
                            expressions.Add(expr);
                        }

                        continue;
                    }

                    CollectExpressions(property.Value, expressions);
                }

                break;

            case JsonValueKind.Array:
                foreach (JsonElement item in element.EnumerateArray())
                {
                    CollectExpressions(item, expressions);
                }

                break;

            default:
                break;
        }
    }

    private static List<string> ExtractMetricCandidates(string expr)
    {
        HashSet<string> excluded = new(_promQlKeywords, StringComparer.Ordinal);

        foreach (string label in ExtractLabelNames(expr))
        {
            excluded.Add(label);
        }

        foreach (string variable in TemplateVariableNames())
        {
            excluded.Add(variable);
        }

        string normalized = Regex.Replace(StripLiterals(expr), @"\{[^{}]*\}", "{}");
        var candidates = new List<string>();

        foreach (Match match in _identifierRegex.Matches(normalized))
        {
            string token = match.Value;

            int next = match.Index + token.Length;

            while (next < normalized.Length && Char.IsWhiteSpace(normalized[next]))
            {
                next++;
            }

            if (next < normalized.Length && normalized[next] == '(')
            {
                continue;
            }

            if (excluded.Contains(token))
            {
                continue;
            }

            candidates.Add(StripHistogramSuffix(token));
        }

        return candidates;
    }

    private static List<string> ExtractLabelNames(string expr)
    {
        string normalized = StripLiterals(expr);
        var labels = new List<string>();

        foreach (Match match in Regex.Matches(normalized, @"\{([^{}]*)\}"))
        {
            foreach (Match label in _matcherLabelRegex.Matches(match.Groups[1].Value))
            {
                labels.Add(label.Groups[1].Value);
            }
        }

        foreach (Match match in _byGroupRegex.Matches(normalized))
        {
            foreach (string part in match.Groups[1].Value.Split(','))
            {
                string trimmed = part.Trim();

                if (trimmed.Length > 0)
                {
                    labels.Add(trimmed);
                }
            }
        }

        return labels;
    }

    private static List<string> TemplateVariableNames()
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(DashboardPath));

        if (!document.RootElement.TryGetProperty("templating", out JsonElement templating)
            || !templating.TryGetProperty("list", out JsonElement list))
        {
            return [];
        }

        var names = new List<string>();

        foreach (JsonElement variable in list.EnumerateArray())
        {
            if (variable.TryGetProperty("name", out JsonElement name)
                && name.ValueKind == JsonValueKind.String)
            {
                names.Add(name.GetString() ?? String.Empty);
            }
        }

        return names;
    }

    private static string StripLiterals(string expr) =>
        Regex.Replace(expr, "\"(?:\\\\.|[^\"\\\\])*\"", "\"\"");

    private static string StripHistogramSuffix(string name)
    {
        foreach (string suffix in _histogramSuffixes)
        {
            if (name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.Ordinal))
            {
                return name[..^suffix.Length];
            }
        }

        return name;
    }
}
