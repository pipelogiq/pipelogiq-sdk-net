using System.Diagnostics;

using Newtonsoft.Json;

using PipelogiqSDK.Builders;
using PipelogiqSDK.Configuration;
using PipelogiqSDK.Contracts;

using Xunit;

namespace PipelogiqSDK.Tests.Builders;

public sealed class ScheduleHardeningTests
{
    private static PipelogiqRunnerOptions Options() => new() { ApiKey = "private-key", ApiUrl = "https://pipelogiq.test" };

    [Fact]
    public void ScheduleDefinitionsAreStableAndDoNotCaptureCredentialsOrTracing()
    {
        var builder = ScheduleBuilder.Create("daily", Options()).Cron("@daily")
            .WithAction("work", "Handler").AddContextItem("traceparent", "explicit-trace").AddSensitiveContextItem("secret", "value");
        var first = builder.Build();
        using var activity = new Activity("unrelated-parent").Start();
        var second = builder.Build();
        Assert.Equal(JsonConvert.SerializeObject(first), JsonConvert.SerializeObject(second));
        Assert.DoesNotContain("private-key", JsonConvert.SerializeObject(first));
        Assert.DoesNotContain("traceparent", JsonConvert.SerializeObject(first));
        Assert.True(Assert.Single(first.Definition.PipelineContextItems!).IsSensitive);
    }

    [Fact]
    public void OmittedPoliciesStayOmittedAndAllowIsSupported()
    {
        var builder = ScheduleBuilder.Create("daily", Options()).Cron("@daily").WithAction("work", "Handler");
        Assert.Null(builder.Build().OverlapPolicy);
        Assert.Null(builder.Build().CatchupPolicy);
        Assert.Equal("Allow", builder.WithOverlapPolicy(OverlapPolicy.Allow).Build().OverlapPolicy);
        Assert.Equal("None", builder.Catchup(CatchupPolicy.None).Build().CatchupPolicy);
    }

    [Fact]
    public void PositionalStageOptionsRemainOptionsInEveryOverload()
    {
        var options = new StageOptions { MaxRetries = 7 };
        var builder = ScheduleBuilder.Create("daily", Options()).Cron("@daily")
            .WithAction("one", "Handler", options).WithAction<Handler>("two", options).WithAction<Handler>(options);
        Assert.All(builder.Build().Definition.Stages!, stage => { Assert.Null(stage.Input); Assert.Equal(7, stage.Options!.MaxRetries); });
    }

    [Fact]
    public void LabelAliasHasOneWireRepresentationAndScheduleBaseReferencesDoNotLoseMetadata()
    {
        var builder = ScheduleBuilder.Create("daily", Options()).Cron("@daily").WithAction<Handler>();
        MetadataBuilder<ScheduleBuilder> metadata = builder;
        BaseBuilder<ScheduleBuilder> context = builder;
        metadata.AddLabel("workflow", "daily");
#pragma warning disable CS0618
        metadata.AddKeyword("legacy", "retained");
#pragma warning restore CS0618
        context.AddContextItem("count", 42);
        var definition = builder.Build().Definition;
        Assert.Equal(new[] { "daily", "retained" }, definition.PipelineKeywords!.Select(item => item.Value));
        Assert.Equal("42", Assert.Single(definition.PipelineContextItems!).Value);
    }

    [Theory]
    [InlineData(9.5)]
    [InlineData(-1)]
    [InlineData(10.1)]
    [InlineData(2147483648)]
    public void InvalidIntervalIsRejectedWithoutRounding(double seconds)
        => Assert.Throws<ArgumentOutOfRangeException>(() => ScheduleBuilder.Create("daily", Options()).Every(TimeSpan.FromSeconds(seconds)));

    [Theory]
    [InlineData(-0.1)]
    [InlineData(0.1)]
    [InlineData(3601)]
    public void InvalidJitterIsRejectedWithoutRounding(double seconds)
        => Assert.Throws<ArgumentOutOfRangeException>(() => ScheduleBuilder.Create("daily", Options()).Jitter(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void InvalidPoliciesAndPastRunTimeFailLocally()
    {
        var builder = ScheduleBuilder.Create("daily", Options());
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.WithOverlapPolicy((OverlapPolicy)99));
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.Catchup((CatchupPolicy)99));
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.Catchup(CatchupPolicy.All, 1001));
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.RunOnceAt(DateTimeOffset.UtcNow.AddMinutes(-1)));
    }

    private sealed class Handler;
}