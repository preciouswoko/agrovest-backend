using AgroVest.Core.DTOs;
using AgroVest.Core.Entities;
using AgroVest.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using System.Text;
using System.Text.Json;

namespace AgroVest.Infrastructure.Services;

/// <summary>
/// "Norm" — AgroVest's AI Agronomist Agent
///
/// WHY AN AI AGENT:
/// Africa has a massive agricultural extension services gap — there are roughly 1 extension
/// worker per 1,500 farmers (vs. 1:300 recommended). Norm fills this gap 24/7, in multiple
/// Nigerian languages, with real farm context (NDVI, weather, soil, crop stage).
///
/// Architecture: Retrieval-Augmented Generation (RAG) pattern
/// 1. Pull farm context from PostgreSQL (NDVI, soil, crop stage, weather)
/// 2. Inject context into system prompt
/// 3. Send to Claude via Anthropic API
/// 4. Stream back response and persist to DB
/// 5. Full conversation history in PostgreSQL JSONB (Twitter-style message storage)
/// </summary>
public interface INormAgentService
{
    Task<NormChatResponse> ChatAsync(Guid farmerId, NormChatRequest request, CancellationToken ct = default);
    Task<List<NormMessageDto>> GetConversationAsync(Guid conversationId, CancellationToken ct = default);
}

public class NormAgentService : INormAgentService
{
    private readonly AgroVestDbContext _db;
    private readonly HttpClient _http;
    private readonly string _apiKey;
    private static readonly JsonSerializerOptions _json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public NormAgentService(AgroVestDbContext db, IHttpClientFactory httpFactory, IConfiguration config)
    {
        _db = db;
        _http = httpFactory.CreateClient("anthropic");
        _apiKey = config["AI:AnthropicApiKey"] ?? "";
    }

    public async Task<NormChatResponse> ChatAsync(Guid farmerId, NormChatRequest request, CancellationToken ct = default)
    {
        // 1. Load or create conversation
        NormConversation? conv = null;
        if (request.ConversationId.HasValue)
            conv = await _db.NormConversations.FindAsync([request.ConversationId.Value], ct);

        conv ??= new NormConversation
        {
            FarmerId = farmerId,
            FarmId = request.FarmId,
            Messages = new List<NormMessage>()
        };

        // 2. Fetch farm context for RAG
        NormContextDto? ctx = null;
        if (request.FarmId.HasValue)
        {
            var farm = await _db.Farms
                .Include(f => f.CropSeasons)
                .FirstOrDefaultAsync(f => f.Id == request.FarmId.Value && f.FarmerId == farmerId, ct);

            if (farm != null)
            {
                var activeSeason = farm.CropSeasons.OrderByDescending(cs => cs.PlantedDate).FirstOrDefault();
                ctx = new NormContextDto(
                    farm.Name, activeSeason?.CropType, activeSeason?.Stage.ToString(),
                    farm.NdviScore, farm.SoilType, farm.State);
                conv.Context = new Dictionary<string, object>
                {
                    ["farm_name"] = farm.Name,
                    ["state"] = farm.State,
                    ["lga"] = farm.Lga,
                    ["soil_type"] = farm.SoilType ?? "unknown",
                    ["ndvi"] = (double)(farm.NdviScore ?? 0),
                    ["crop"] = activeSeason?.CropType ?? "unknown",
                    ["stage"] = activeSeason?.Stage.ToString() ?? "unknown",
                    ["size_ha"] = (double)farm.SizeHectares
                };
            }
        }

        // 3. Add user message to history
        conv.Messages.Add(new NormMessage { Role = "user", Content = request.Message });

        // 4. Build system prompt (RAG injection)
        var systemPrompt = BuildSystemPrompt(ctx, conv.Context);

        // 5. Call Claude API (if key available), else fallback
        string reply;
        if (!string.IsNullOrEmpty(_apiKey))
        {
            reply = await CallClaudeAsync(systemPrompt, conv.Messages, ct);
        }
        else
        {
            reply = GenerateFallbackResponse(request.Message, ctx);
        }

        // 6. Add assistant reply to history
        conv.Messages.Add(new NormMessage { Role = "assistant", Content = reply });

        // 7. Persist conversation
        if (conv.Id == Guid.Empty || !await _db.NormConversations.AnyAsync(c => c.Id == conv.Id, ct))
        {
            _db.NormConversations.Add(conv);
        }
        conv.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        return new NormChatResponse(
            conv.Id, reply,
            conv.Messages.Select(m => new NormMessageDto(m.Role, m.Content, m.Timestamp)).ToList(),
            ctx);
    }

    private string BuildSystemPrompt(NormContextDto? ctx, Dictionary<string, object>? rawCtx)
    {
        var sb = new StringBuilder();
        sb.AppendLine("You are Norm, AgroVest Africa's AI Agricultural Advisor. You are a world-class agronomist with deep expertise in West African farming — particularly Nigerian crops including maize, rice, groundnut, cassava, sorghum, yam, and plantain.");
        sb.AppendLine();
        sb.AppendLine("Your role:");
        sb.AppendLine("- Provide practical, actionable agronomic advice tailored to the farmer's specific context");
        sb.AppendLine("- Account for Nigerian market prices, locally available inputs (Notore, Indorama fertilizers), and IITA crop varieties");
        sb.AppendLine("- Give advice in simple, clear language. The farmer may have limited formal education");
        sb.AppendLine("- Always consider offline/low-connectivity constraints");
        sb.AppendLine("- Flag pest/disease alerts, suggest timing for inputs, and recommend when to contact extension agents");
        sb.AppendLine("- When relevant, mention the financial impact (cost of inputs, expected ROI)");
        sb.AppendLine();

        if (ctx != null)
        {
            sb.AppendLine("FARM CONTEXT (use this to personalize your response):");
            sb.AppendLine($"- Farm: {ctx.FarmName}");
            sb.AppendLine($"- Location: {ctx.State}, Nigeria");
            sb.AppendLine($"- Current Crop: {ctx.CropType ?? "Not specified"}");
            sb.AppendLine($"- Growth Stage: {ctx.Stage ?? "Unknown"}");
            sb.AppendLine($"- Soil Type: {ctx.SoilType ?? "Unknown"}");
            sb.AppendLine($"- NDVI Score: {ctx.NdviScore?.ToString("F2") ?? "N/A"} (0=bare soil, 1=dense vegetation)");
            sb.AppendLine();
        }

        sb.AppendLine("Keep responses concise but complete. Use numbered steps for recommendations. Always end with a follow-up question to understand the farmer's situation better.");
        return sb.ToString();
    }

    private async Task<string> CallClaudeAsync(string systemPrompt, List<NormMessage> history, CancellationToken ct)
    {
        var messages = history.Select(m => new { role = m.Role, content = m.Content }).ToList();

        var payload = new
        {
            model = "claude-sonnet-4-20250514",
            max_tokens = 1024,
            system = systemPrompt,
            messages
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages");
        req.Headers.Add("x-api-key", _apiKey);
        req.Headers.Add("anthropic-version", "2023-06-01");
        req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var resp = await _http.SendAsync(req, ct);
        var json = await resp.Content.ReadAsStringAsync(ct);

        if (!resp.IsSuccessStatusCode)
            return $"Norm is temporarily unavailable. Please try again shortly. (Error: {resp.StatusCode})";

        using var doc = JsonDocument.Parse(json);
        return doc.RootElement
            .GetProperty("content")[0]
            .GetProperty("text")
            .GetString() ?? "No response generated.";
    }

    private static string GenerateFallbackResponse(string message, NormContextDto? ctx)
    {
        // Smart rule-based fallback when no API key
        var lower = message.ToLower();

        if (lower.Contains("yellow") || lower.Contains("yellowing"))
            return ctx?.SoilType?.ToLower().Contains("sandy") == true
                ? $"Yellowing in Sandy Loam soil like yours in {ctx?.State} is often a nitrogen or potassium deficiency. Apply 1-2 bags of Urea (46% N) per hectare, dissolved and applied at the base of plants. Also check soil pH — it should be between 5.5 and 6.8 for most crops. What's your current crop stage?"
                : "Leaf yellowing can indicate nitrogen deficiency, waterlogging, or pest damage. Can you describe where on the plant the yellowing starts — tips, edges, or between the veins? That will help me identify the exact cause.";

        if (lower.Contains("fertilizer") || lower.Contains("npk"))
            return $"For {ctx?.CropType ?? "your crop"} in the {ctx?.Stage ?? "current"} stage, I recommend:\n1. Base dressing: NPK 15-15-15 at 200kg/Ha at planting\n2. Top dressing: Urea at 100kg/Ha at 4-6 weeks after emergence\n3. Apply when soil is moist — never on dry soil\nNotore NPK from your nearest agro-dealer is reliable and CBN-subsidized. Would you like me to calculate the exact quantities for your farm size?";

        if (lower.Contains("pest") || lower.Contains("insect") || lower.Contains("disease"))
            return "Pest management depends on the specific pest. Can you describe:\n1. What part of the plant is affected?\n2. What does the damage look like (holes, discolouration, wilting)?\n3. Did you notice any insects directly?\nThis will help me recommend the right treatment — either cultural (timing, spacing) or chemical (Lambda-Cyhalothrin for most sucking pests).";

        if (lower.Contains("loan") || lower.Contains("credit") || lower.Contains("finance"))
            return "AgroVest can provide input financing for your crop season. Based on your farm profile, you may qualify for a loan of ₦50,000 to ₦2,000,000 at 5-7% flat rate. Your cooperative cluster membership improves your credit score significantly. Shall I walk you through the application steps, or connect you with your cluster agent?";

        return $"Hello! I'm Norm, your AgroVest agronomist. I'm here to help you with planting, soil management, pest control, input recommendations, and financial planning for your farm{(ctx?.FarmName != null ? $" ({ctx.FarmName})" : "")}. What specific challenge are you facing today?";
    }

    public async Task<List<NormMessageDto>> GetConversationAsync(Guid conversationId, CancellationToken ct = default)
    {
        var conv = await _db.NormConversations.FindAsync([conversationId], ct);
        if (conv == null) return [];
        return conv.Messages.Select(m => new NormMessageDto(m.Role, m.Content, m.Timestamp)).ToList();
    }
}
