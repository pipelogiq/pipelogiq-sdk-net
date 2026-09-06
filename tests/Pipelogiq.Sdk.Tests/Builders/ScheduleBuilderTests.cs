using PipelogiqSDK.Builders;
using PipelogiqSDK.Configuration;
using PipelogiqSDK.Contracts;

using Xunit;

namespace PipelogiqSDK.Tests.Builders;

public sealed class ScheduleBuilderTests
{
    [Fact]
    public void Cron_BuildsTheDocumentedUpsertBody()
    {
        var request = ScheduleBuilder
            .Create("dispatch-due-emails", CreateOptions())
            .Cron("*/1 * * * *", timeZone: "Europe/Madrid")
            .WithAction("dispatch", "DispatchDueEmailsHandler", new { batchSize = 200 })
            .WithOverlapPolicy(OverlapPolicy.Skip)
            .Catchup(CatchupPolicy.None)
            .Jitter(TimeSpan.FromSeconds(15))
            .AddKeyword("owner", "tiqet")
            .Build();

        Assert.Equal("Cron", request.Kind);
        Assert.Equal("*/1 * * * *", request.CronExpression);
        Assert.Equal("Europe/Madrid", request.TimeZone);
        Assert.Equal("Skip", request.OverlapPolicy);
        Assert.Equal("None", request.CatchupPolicy);
        Assert.Equal(15, request.JitterSeconds);
        Assert.Null(request.IntervalSeconds);
        Assert.Null(request.RunAt);

        Assert.Equal("dispatch-due-emails", request.Definition.Name);
        var stage = Assert.Single(request.Definition.Stages!);
        Assert.Equal("dispatch", stage.StageName);
        Assert.Equal("DispatchDueEmailsHandler", stage.StageHandlerName);
        Assert.Contains("batchSize", (string)stage.Input!);

        // A keyword belongs on the definition, because that is what each firing
        // creates — not on the upsert envelope.
        var keyword = Assert.Single(request.Definition.PipelineKeywords!, k => k.Key == "owner");
        Assert.Equal("tiqet", keyword.Value);
    }

    [Fact]
    public void Every_UsesTheIntervalKindAndDropsTheCronExpression()
    {
        var request = ScheduleBuilder
            .Create("poll-inbox", CreateOptions())
            .Cron("*/1 * * * *")
            .Every(TimeSpan.FromMinutes(5))
            .WithAction("poll", "PollInboxHandler")
            .Build();

        Assert.Equal("Interval", request.Kind);
        Assert.Equal(300, request.IntervalSeconds);
        Assert.Null(request.CronExpression);
    }

    [Fact]
    public void RunOnceAt_UsesTheOnceKind()
    {
        var runAt = DateTimeOffset.UtcNow.AddHours(1);

        var request = ScheduleBuilder
            .Create("one-shot", CreateOptions())
            .RunOnceAt(runAt)
            .WithAction("migrate", "MigrateHandler")
            .Build();

        Assert.Equal("Once", request.Kind);
        Assert.Equal(runAt, request.RunAt);
        Assert.Null(request.CronExpression);
        Assert.Null(request.IntervalSeconds);
    }

    [Fact]
    public void Every_BelowTheServerMinimum_IsRejectedLocally()
    {
        // The server enforces a 10-second floor; failing here turns a round trip
        // and a problem+json into a compile-time-adjacent mistake.
        var builder = ScheduleBuilder.Create("too-fast", CreateOptions());

        Assert.Throws<ArgumentOutOfRangeException>(() => builder.Every(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void Jitter_Negative_IsRejected()
    {
        var builder = ScheduleBuilder.Create("negative", CreateOptions());

        Assert.Throws<ArgumentOutOfRangeException>(() => builder.Jitter(TimeSpan.FromSeconds(-1)));
    }

    [Fact]
    public void Catchup_NonPositiveBudget_IsRejected()
    {
        var builder = ScheduleBuilder.Create("budget", CreateOptions());

        Assert.Throws<ArgumentOutOfRangeException>(() => builder.Catchup(CatchupPolicy.All, 0));
    }

    [Fact]
    public void Catchup_All_CarriesItsBudget()
    {
        var request = ScheduleBuilder
            .Create("backfill", CreateOptions())
            .Cron("0 * * * *")
            .Catchup(CatchupPolicy.All, 24)
            .WithAction("backfill", "BackfillHandler")
            .Build();

        Assert.Equal("All", request.CatchupPolicy);
        Assert.Equal(24, request.CatchupMax);
    }

    [Fact]
    public void Build_WithoutATrigger_IsRejected()
    {
        // Cron is the default kind, so a builder with no trigger call has no
        // expression and must not silently produce an invalid upsert.
        var builder = ScheduleBuilder
            .Create("no-trigger", CreateOptions())
            .WithAction("work", "WorkHandler");

        var error = Assert.Throws<InvalidOperationException>(() => builder.Build());
        Assert.Contains("Cron", error.Message);
    }

    [Fact]
    public void Create_WithBlankName_IsRejected()
    {
        Assert.Throws<ArgumentException>(() => ScheduleBuilder.Create("   ", CreateOptions()));
    }

    [Fact]
    public void SensitiveContext_LandsOnTheDefinitionAndKeepsItsFlag()
    {
        var request = ScheduleBuilder
            .Create("with-context", CreateOptions())
            .Cron("@daily")
            .AddContextItem("tenantId", "tenant-7")
            .AddSensitiveContextItem("accessToken", "must-not-be-logged")
            .WithAction("work", "WorkHandler")
            .Build();

        var items = request.Definition.PipelineContextItems!;
        Assert.True(Assert.Single(items, item => item.Key == "accessToken").IsSensitive);
        Assert.False(Assert.Single(items, item => item.Key == "tenantId").IsSensitive);
    }

    [Fact]
    public void PlaceholdersAreCarriedThroughVerbatim()
    {
        // The three placeholders are substituted server side, at firing time, so
        // the SDK must not touch them.
        var request = ScheduleBuilder
            .Create("templated", CreateOptions())
            .Cron("@hourly")
            .WithAction("work", "WorkHandler", new { window = "{{scheduledFor}}", run = "{{runId}}" })
            .Build();

        var input = (string)Assert.Single(request.Definition.Stages!).Input!;
        Assert.Contains("{{scheduledFor}}", input);
        Assert.Contains("{{runId}}", input);
    }

    private static PipelogiqRunnerOptions CreateOptions() => new()
    {
        ApiUrl = "https://pipelogiq.test",
        ApiKey = "api-key-value"
    };
}
