using StackExchange.Redis;
using System.Text.Json;

namespace AgroVest.Infrastructure.Redis;

/// <summary>
/// Redis service implementing patterns from the system design document:
/// - DoorDash: Distributed locks (SETNX) to prevent race conditions
/// - DoorDash: Geospatial indexing (GEOADD/GEORADIUS) for farm locations
/// - Hotstar: Circuit breaker state tracking
/// - Flipkart: Atomic inventory with DECR (loan credit pool)
/// - Twitter: Timeline/feed caching
/// </summary>
public interface ICacheService
{
    Task<T?> GetAsync<T>(string key) where T : class;
    Task SetAsync<T>(string key, T value, TimeSpan? expiry = null) where T : class;
    Task DeleteAsync(string key);
    Task<bool> AcquireLockAsync(string resource, string token, TimeSpan expiry);
    Task ReleaseLockAsync(string resource, string token);
    Task<long> IncrementAsync(string key);
    Task<long> DecrementAsync(string key);
    Task<bool> KeyExistsAsync(string key);
    Task InvalidatePatternAsync(string pattern);
    // Farm location geo ops
    Task GeoAddFarmAsync(Guid farmId, double longitude, double latitude);
    Task<IEnumerable<string>> GeoRadiusAsync(double longitude, double latitude, double radiusKm);
    // Unread alert counter (Twitter notification pattern)
    Task<long> IncrAlertCountAsync(Guid userId);
    Task<long> GetAlertCountAsync(Guid userId);
    Task ResetAlertCountAsync(Guid userId);
}

public class RedisCacheService : ICacheService
{
    private readonly IConnectionMultiplexer _redis;
    private readonly IDatabase _db;
    private static readonly JsonSerializerOptions _json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public RedisCacheService(IConnectionMultiplexer redis)
    {
        _redis = redis;
        _db = redis.GetDatabase();
    }

    //public async Task<T?> GetAsync<T>(string key) where T : class
    //{
    //    var val = await _db.StringGetAsync(key);
    //    if (!val.HasValue) return null;
    //    return JsonSerializer.Deserialize<T>(val!, _json);
    //}
    public async Task<T?> GetAsync<T>(string key) where T : class
    {
        var val = await _db.StringGetAsync(key);
        if (!val.HasValue) return null;
        return JsonSerializer.Deserialize<T>((string)val!, _json);
    }
    public async Task SetAsync<T>(string key, T value, TimeSpan? expiry = null) where T : class
    {
        var json = JsonSerializer.Serialize(value, _json);
        await _db.StringSetAsync(key, json, expiry ?? TimeSpan.FromMinutes(15));
    }

    public async Task DeleteAsync(string key) => await _db.KeyDeleteAsync(key);

    /// <summary>
    /// DoorDash distributed lock pattern: prevents two requests processing same resource.
    /// SETNX = SET if Not eXists. First caller wins. Second gets false.
    /// </summary>
    public async Task<bool> AcquireLockAsync(string resource, string token, TimeSpan expiry)
    {
        var lockKey = $"lock:{resource}";
        return await _db.StringSetAsync(lockKey, token, expiry, When.NotExists);
    }

    public async Task ReleaseLockAsync(string resource, string token)
    {
        // Lua script ensures atomic check-and-delete (only release YOUR lock)
        const string lua = @"
            if redis.call('GET', KEYS[1]) == ARGV[1] then
                return redis.call('DEL', KEYS[1])
            else
                return 0
            end";
        await _db.ScriptEvaluateAsync(lua, [$"lock:{resource}"], [token]);
    }

    /// <summary>
    /// Flipkart Big Billion Day: atomic increment for distributed counters
    /// Used for loan application IDs, order sequence numbers
    /// </summary>
    public async Task<long> IncrementAsync(string key) => await _db.StringIncrementAsync(key);

    /// <summary>
    /// Flipkart DECR: atomic inventory decrement to prevent overselling of credit pool
    /// </summary>
    public async Task<long> DecrementAsync(string key) => await _db.StringDecrementAsync(key);

    public async Task<bool> KeyExistsAsync(string key) => await _db.KeyExistsAsync(key);

    public async Task InvalidatePatternAsync(string pattern)
    {
        var server = _redis.GetServer(_redis.GetEndPoints().First());
        var keys = server.Keys(pattern: pattern).ToArray();
        if (keys.Length > 0)
            await _db.KeyDeleteAsync(keys);
    }

    /// <summary>
    /// DoorDash geo-pattern: store farm GPS coords for proximity queries
    /// GEOADD farms longitude latitude farmId
    /// </summary>
    public async Task GeoAddFarmAsync(Guid farmId, double longitude, double latitude)
    {
        await _db.GeoAddAsync("farms:geo", longitude, latitude, farmId.ToString());
    }

    /// <summary>
    /// GEORADIUS to find farms within km radius (agent territory, delivery routing)
    /// </summary>
    public async Task<IEnumerable<string>> GeoRadiusAsync(double longitude, double latitude, double radiusKm)
    {
        var results = await _db.GeoRadiusAsync("farms:geo", longitude, latitude,
            radiusKm, GeoUnit.Kilometers, order: Order.Ascending, count: 50);
        return results.Select(r => r.Member.ToString());
    }

    // Twitter notification pattern: O(1) unread count per user
    public async Task<long> IncrAlertCountAsync(Guid userId)
        => await _db.StringIncrementAsync($"alerts:unread:{userId}");

    public async Task<long> GetAlertCountAsync(Guid userId)
    {
        var val = await _db.StringGetAsync($"alerts:unread:{userId}");
        return val.HasValue ? (long)val : 0;
    }

    public async Task ResetAlertCountAsync(Guid userId)
        => await _db.KeyDeleteAsync($"alerts:unread:{userId}");
}

// Circuit Breaker for external services (Hotstar pattern)
public enum CircuitState { Closed, Open, HalfOpen }

public class CircuitBreaker
{
    private readonly IDatabase _db;
    private readonly string _serviceName;
    private readonly int _threshold;
    private readonly TimeSpan _timeout;

    public CircuitBreaker(IConnectionMultiplexer redis, string serviceName,
        int failureThreshold = 5, TimeSpan? openTimeout = null)
    {
        _db = redis.GetDatabase();
        _serviceName = serviceName;
        _threshold = failureThreshold;
        _timeout = openTimeout ?? TimeSpan.FromSeconds(60);
    }

    public async Task<CircuitState> GetStateAsync()
    {
        var state = await _db.StringGetAsync($"circuit:{_serviceName}:state");
        if (!state.HasValue) return CircuitState.Closed;
        return Enum.Parse<CircuitState>(state!);
    }

    public async Task RecordFailureAsync()
    {
        var key = $"circuit:{_serviceName}:failures";
        var count = await _db.StringIncrementAsync(key);
        await _db.KeyExpireAsync(key, TimeSpan.FromMinutes(5));
        if (count >= _threshold)
        {
            await _db.StringSetAsync($"circuit:{_serviceName}:state", CircuitState.Open.ToString(), _timeout);
        }
    }

    public async Task RecordSuccessAsync()
    {
        await _db.KeyDeleteAsync($"circuit:{_serviceName}:failures");
        await _db.StringSetAsync($"circuit:{_serviceName}:state", CircuitState.Closed.ToString());
    }
}
