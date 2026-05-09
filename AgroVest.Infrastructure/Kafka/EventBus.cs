using Confluent.Kafka;
using Microsoft.Extensions.Configuration;
using System.Text.Json;

namespace AgroVest.Infrastructure.Kafka;

/// <summary>
/// Kafka event bus — Goldman Sachs pattern:
/// Each domain has its own topic (like Goldman's per-bank queue).
/// This ensures: zero message loss, independent scaling, natural backpressure.
/// 
/// Topics:
/// - agrovest.loans      — loan lifecycle events (applied, approved, disbursed, repaid)
/// - agrovest.orders     — marketplace order events
/// - agrovest.alerts     — real-time farm alert events
/// - agrovest.analytics  — audit trail & analytics events (Kafka as event log)
/// - agrovest.weather    — background weather ingestion events
/// </summary>
public interface IEventBus
{
    Task PublishAsync<T>(string topic, string key, T message) where T : class;
}

public class KafkaEventBus : IEventBus, IDisposable
{
    private readonly IProducer<string, string> _producer;
    private static readonly JsonSerializerOptions _json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public KafkaEventBus(IConfiguration config)
    {
        var bootstrapServers = config["Kafka:BootstrapServers"] ?? "localhost:9092";
        var producerConfig = new ProducerConfig
        {
            BootstrapServers = bootstrapServers,
            Acks = Acks.All, // Goldman pattern: durability over speed for financial events
            EnableIdempotence = true, // prevent duplicate production (idempotency)
            MaxInFlight = 1, // strict ordering within partition
            CompressionType = CompressionType.Snappy,
            LingerMs = 5, // small batching for throughput
            MessageTimeoutMs = 10000
        };
        _producer = new ProducerBuilder<string, string>(producerConfig).Build();
    }

    public async Task PublishAsync<T>(string topic, string key, T message) where T : class
    {
        var json = JsonSerializer.Serialize(message, _json);
        var kafkaMessage = new Message<string, string>
        {
            Key = key,
            Value = json,
            Headers = new Headers
            {
                { "event-type", System.Text.Encoding.UTF8.GetBytes(typeof(T).Name) },
                { "timestamp", System.Text.Encoding.UTF8.GetBytes(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString()) }
            }
        };

        await _producer.ProduceAsync(topic, kafkaMessage);
    }

    public void Dispose() => _producer?.Dispose();
}

// Event models
public record LoanEvent(Guid LoanId, Guid FarmerId, decimal Amount, string Status, DateTime OccurredAt);
public record OrderEvent(Guid OrderId, Guid FarmerId, decimal TotalAmount, string Status, DateTime OccurredAt);
public record AlertEvent(Guid FarmId, Guid FarmerId, string Severity, string Title, string Message, DateTime OccurredAt);
public record WeatherSyncEvent(Guid FarmId, double Latitude, double Longitude);
public record AnalyticsEvent(string EventName, Guid? UserId, Dictionary<string, object>? Properties, DateTime OccurredAt);

// Kafka topics registry
public static class KafkaTopics
{
    public const string Loans = "agrovest.loans";
    public const string Orders = "agrovest.orders";
    public const string Alerts = "agrovest.alerts";
    public const string Analytics = "agrovest.analytics";
    public const string Weather = "agrovest.weather";
}
