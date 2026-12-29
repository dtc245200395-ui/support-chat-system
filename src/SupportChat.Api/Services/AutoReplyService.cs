using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using SupportChat.Api.Hubs;

namespace SupportChat.Api.Services;

public interface IAutoReplyService
{
    /// <summary>Gửi câu hỏi của khách cho trợ lý AI xử lý nền (không chặn luồng chat).</summary>
    void Queue(Guid conversationId, string question);
}

/// <summary>
/// Trợ lý AI tự trả lời câu hỏi gợi ý / câu hỏi dễ khi chưa có nhân viên tham gia.
/// 1) Bộ FAQ có sẵn (nhanh, không cần mạng).
/// 2) Nếu cấu hình Ai:GeminiApiKey thì dùng Gemini cho các câu còn lại.
/// Câu khó → không trả lời, để nhân viên xử lý.
/// </summary>
public sealed class AutoReplyService(
    IServiceScopeFactory scopeFactory,
    IHubContext<ChatHub> hub,
    IHttpClientFactory httpFactory,
    IConfiguration config,
    ILogger<AutoReplyService> logger) : IAutoReplyService
{
    public const string BotName = "Trợ lý AI";

    private sealed record FaqRule(string[] Keywords, string Answer);

    private static readonly FaqRule[] Rules =
    [
        new(["gap nhan vien", "nhan vien tu van", "tu van vien", "gap nguoi", "nguoi that", "nhan vien"],
            "Mình đã báo cho nhân viên tư vấn. Bạn vui lòng chờ trong giây lát, nhân viên sẽ vào hỗ trợ bạn ngay nhé!"),
        new(["tinh trang don", "don hang", "van don", "ma don", "kiem tra don"],
            "Để kiểm tra đơn hàng, bạn vui lòng gửi giúp mình **mã đơn hàng** hoặc **số điện thoại đặt hàng**. Nhân viên sẽ tra cứu và phản hồi ngay. Bạn cũng có thể xem trong mục \"Đơn hàng của tôi\" trên website."),
        new(["thanh toan", "loi thanh toan", "chuyen khoan", "the ngan hang", "tru tien"],
            "Nếu gặp lỗi thanh toán, bạn thử: (1) kiểm tra số dư/hạn mức thẻ, (2) thử lại bằng phương thức khác (COD, chuyển khoản, ví điện tử), (3) tải lại trang rồi thanh toán lại. Nếu đã bị trừ tiền mà đơn chưa lên, hãy gửi mã giao dịch để nhân viên kiểm tra."),
        new(["doi tra", "bao hanh", "hoan tien", "tra hang", "doi hang"],
            "Chính sách đổi trả: đổi/trả trong 7 ngày kể từ khi nhận hàng, sản phẩm còn nguyên tem, hộp và chưa qua sử dụng. Sản phẩm lỗi do nhà sản xuất được bảo hành theo thời hạn ghi trên phiếu. Hoàn tiền trong 3-5 ngày làm việc sau khi nhận lại hàng."),
        new(["giao hang", "phi ship", "van chuyen", "thoi gian giao", "phi giao", "ship"],
            "Giao hàng: nội thành 1-2 ngày, tỉnh khác 2-5 ngày làm việc. Phí ship từ 20.000đ, **miễn phí cho đơn từ 500.000đ**. Bạn sẽ nhận mã vận đơn qua SMS/email khi đơn được gửi đi."),
        new(["khuyen mai", "giam gia", "uu dai", "voucher", "ma giam", "sale"],
            "Hiện shop đang có: giảm 10% cho đơn đầu tiên, miễn phí vận chuyển đơn từ 500.000đ và nhiều voucher theo mùa. Bạn nhập mã khi thanh toán để được áp dụng nhé!"),
        new(["gio lam viec", "mo cua", "may gio", "hotline", "lien he", "dia chi"],
            "Shop hỗ trợ trực tuyến từ 8:00 đến 22:00 mỗi ngày. Bạn có thể nhắn ngay tại đây, nhân viên sẽ phản hồi sớm nhất."),
        new(["cam on", "thanks", "thank you"],
            "Rất vui được hỗ trợ bạn! Nếu cần thêm gì, bạn cứ nhắn tại đây nhé 😊")
    ];

    private static readonly string[] Greetings = ["hi", "hello", "helo", "alo", "chao", "xin chao", "chao ban", "chao shop"];

    private const string ShopKnowledge = """
        Bạn là trợ lý AI chăm sóc khách hàng của một cửa hàng bán lẻ trực tuyến. Trả lời bằng tiếng Việt, ngắn gọn (tối đa 3 câu), lịch sự.
        Thông tin cửa hàng:
        - Giao hàng nội thành 1-2 ngày, tỉnh khác 2-5 ngày. Phí ship từ 20.000đ, miễn phí đơn từ 500.000đ.
        - Đổi trả trong 7 ngày, sản phẩm còn nguyên tem hộp. Hoàn tiền 3-5 ngày làm việc.
        - Khuyến mại: giảm 10% đơn đầu tiên, voucher theo mùa.
        - Thanh toán: COD, chuyển khoản, thẻ, ví điện tử.
        - Hỗ trợ 8:00-22:00 mỗi ngày.
        Chỉ trả lời các câu hỏi chung, dễ. Nếu cần tra cứu đơn hàng cụ thể, khiếu nại, thông tin cá nhân hoặc bạn không chắc chắn, chỉ trả lời đúng một từ: NO_ANSWER
        """;

    public void Queue(Guid conversationId, string question)
    {
        if (!config.GetValue("Ai:Enabled", true) || string.IsNullOrWhiteSpace(question)) return;
        _ = Task.Run(() => RunAsync(conversationId, question));
    }

    private async Task RunAsync(Guid conversationId, string question)
    {
        try
        {
            var answer = AnswerFromFaq(question) ?? await AnswerFromGeminiAsync(question);
            if (answer is null) return;

            await Task.Delay(900); // tạo cảm giác tự nhiên

            using var scope = scopeFactory.CreateScope();
            var chat = scope.ServiceProvider.GetRequiredService<IChatService>();
            var message = await chat.AddBotMessageAsync(conversationId, BotName, answer);
            if (message is null) return; // phiên đã đóng/đã có nhân viên

            await hub.Clients.Group(ChatHub.GetConversationGroup(conversationId)).SendAsync("ReceiveMessage", message);
            await hub.Clients.Group(ChatHub.AgentsLobbyGroup).SendAsync("ConversationActivity", new
            {
                conversationId,
                lastMessagePreview = message.Content.Length > 100 ? message.Content[..97] + "..." : message.Content,
                sentAt = message.SentAt,
                senderName = message.SenderName,
                senderRole = message.SenderRole.ToString()
            });
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "AutoReply failed for conversation {ConversationId}", conversationId);
        }
    }

    private static string Normalize(string text)
    {
        var lower = text.Trim().ToLowerInvariant().Replace('đ', 'd');
        var sb = new StringBuilder(lower.Length);
        foreach (var c in lower.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        }
        return sb.ToString();
    }

    internal static string? AnswerFromFaq(string question)
    {
        var text = Normalize(question).TrimEnd('!', '.', '?', ' ');

        if (Greetings.Contains(text))
            return "Xin chào! Mình là trợ lý AI của shop 😊 Bạn cần hỗ trợ về đơn hàng, thanh toán, đổi trả, giao hàng hay khuyến mại? Bạn cứ nhắn nhé!";

        FaqRule? best = null;
        var bestScore = 0;
        foreach (var rule in Rules)
        {
            var score = rule.Keywords.Count(k => text.Contains(k));
            if (score > bestScore) { best = rule; bestScore = score; }
        }
        return best?.Answer;
    }

    private async Task<string?> AnswerFromGeminiAsync(string question)
    {
        var apiKey = config["Ai:GeminiApiKey"] ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY");
        if (string.IsNullOrWhiteSpace(apiKey)) return null;

        var model = config["Ai:Model"] ?? "gemini-2.0-flash";
        var http = httpFactory.CreateClient();
        http.Timeout = TimeSpan.FromSeconds(12);

        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent");
        request.Headers.Add("x-goog-api-key", apiKey);
        request.Content = JsonContent.Create(new
        {
            system_instruction = new { parts = new[] { new { text = ShopKnowledge } } },
            contents = new[] { new { role = "user", parts = new[] { new { text = question } } } },
            generationConfig = new { temperature = 0.3, maxOutputTokens = 256 }
        });

        using var response = await http.SendAsync(request);
        if (!response.IsSuccessStatusCode)
        {
            logger.LogWarning("Gemini returned {Status}", (int)response.StatusCode);
            return null;
        }

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var text = doc.RootElement
            .GetProperty("candidates")[0].GetProperty("content").GetProperty("parts")[0]
            .GetProperty("text").GetString()?.Trim();

        return string.IsNullOrWhiteSpace(text) || text.Contains("NO_ANSWER", StringComparison.OrdinalIgnoreCase)
            ? null
            : text;
    }
}
