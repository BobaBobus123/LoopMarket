using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using TradeStorm.Api.Data;
using TradeStorm.Api.Hubs;
using TradeStorm.Api.Models;
using TradeStorm.Api.Services;

namespace TradeStorm.Api.Controllers;

[Authorize]
[Route("api/messages")]
[ApiController]
[Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("GlobalApiLimit")]
public class MessagesController : ControllerBase
{
    private readonly AppDbContext _context;

    public MessagesController(AppDbContext context)
    {
        _context = context;
    }

    // Отримати історію повідомлень між поточним користувачем та співрозмовником
        // Відправка повідомлення через REST API
    [HttpPost("send")]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("MessagesLimit")]
    public async Task<IActionResult> SendMessage(
        [FromBody] SendMessageDto dto, 
        [FromServices] IHubContext<ChatHub> hubContext,
        [FromServices] TelegramBotService? telegramService = null,
        [FromServices] IBackgroundTaskQueue? taskQueue = null,
        [FromServices] IEmailService? emailService = null)
    {
        var userIdString = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdString, out int senderId)) return Unauthorized();

        if (string.IsNullOrWhiteSpace(dto.Text))
            return BadRequest(new { error = "Повідомлення не може бути порожнім" });

        if (dto.Text.Length > 2000)
            return BadRequest(new { error = "Повідомлення занадто довге (максимум 2000 символів)" });

        if (senderId == dto.ReceiverId)
            return BadRequest(new { error = "Неможливо надіслати повідомлення самому собі" });

        // 🛡️ Захист від подвійного кліку та спам-ботів: однаковий текст тому ж адресату протягом 2 секунд
        var trimmedText = dto.Text.Trim();
        var isDuplicate = await _context.Messages.AnyAsync(m =>
            m.SenderId == senderId &&
            m.ReceiverId == dto.ReceiverId &&
            m.Text == trimmedText &&
            m.SentAt >= DateTime.UtcNow.AddSeconds(-2));
        if (isDuplicate)
        {
            return BadRequest(new { error = "Зачекайте секунду перед повторною відправкою однакового повідомлення." });
        }

        var sender = await _context.Users.FindAsync(senderId);
        if (sender != null)
        {
            if (sender.IsBanned)
                return StatusCode(403, new { error = "Ваш акаунт заблоковано адміністратором" });
            if (sender.MutedUntil.HasValue && sender.MutedUntil > DateTime.UtcNow)
                return StatusCode(403, new { error = $"Вам обмежено відправку повідомлень до {sender.MutedUntil:yyyy-MM-dd HH:mm}" });
        }

        var receiver = await _context.Users.FindAsync(dto.ReceiverId);
        if (receiver == null)
            return NotFound(new { error = "Отримувача не знайдено" });

        // 🛡️ АНТИШАХРАЙСЬКИЙ ФІЛЬТР: Перевірка на фішинг, підроблені сайти оплат та скорочувачі посилань
        if (PhishingGuard.IsPhishingOrScam(dto.Text, out var scamReason))
        {
            Console.WriteLine($"🚨 [Антифрод REST] Заблоковано фішингове повідомлення від ID {senderId}: '{dto.Text}' ({scamReason})");

            var autoComplaint = new Complaint
            {
                ReporterId = dto.ReceiverId,
                TargetUserId = senderId,
                Reason = "Автоматичний захист: спроба фішингу або підозріле платіжне посилання",
                Details = $"Виявлена загроза: {scamReason}\nТекст: {dto.Text.Trim()}",
                Status = ComplaintStatus.Pending,
                CreatedAt = DateTime.UtcNow
            };
            _context.Complaints.Add(autoComplaint);

            var auditLog = new AdminAuditLog
            {
                AdminId = 1,
                AdminEmail = "security-guard@loopmarket.ua",
                Action = "ANTIFRAUD_PHISHING_BLOCKED",
                TargetType = "User",
                TargetId = senderId,
                Details = $"Спроба надсилання фішингу користувачу {dto.ReceiverId} через REST. Причина: {scamReason}. Текст: {dto.Text.Trim()}",
                CreatedAt = DateTime.UtcNow
            };
            _context.AdminAuditLogs.Add(auditLog);
            await _context.SaveChangesAsync();

            return BadRequest(new { error = $"🛡️ Повідомлення заблоковано системою безпеки Loop Захист! {scamReason}. Для вашої безпеки надсилання сторонніх платіжних та підозрілих посилань суворо заборонено." });
        }

        var msg = new Message
        {
            SenderId = senderId,
            ReceiverId = dto.ReceiverId,
            Text = dto.Text.Trim(),
            SentAt = DateTime.UtcNow,
            IsRead = false
        };

        _context.Messages.Add(msg);
        await _context.SaveChangesAsync();

        try
        {
            var conns = ChatHub.GetConnectionsForUser(dto.ReceiverId);
            if (conns.Count > 0)
            {
                await hubContext.Clients.Clients(conns).SendAsync("ReceiveMessage", senderId, msg.Text, msg.SentAt);
            }
            else
            {
                await hubContext.Clients.User(dto.ReceiverId.ToString()).SendAsync("ReceiveMessage", senderId, msg.Text, msg.SentAt);
            }



            var senderName = $"{sender?.FirstName} {sender?.LastName}".Trim();
            if (string.IsNullOrWhiteSpace(senderName)) senderName = sender?.Email ?? "Користувач";

            // 1. Сповіщення в Telegram (якщо підключено)
            if (receiver != null && receiver.TelegramChatId != 0 && receiver.ReceiveTelegramNotifications && telegramService != null)
            {
                var targetChatId = receiver.TelegramChatId;
                var notificationText = $"💬 Нове повідомлення від {senderName}:\n\"{dto.Text.Trim()}\"\n\nПерейдіть на Loop Market, щоб відповісти!";
                if (taskQueue != null)
                {
                    await taskQueue.QueueBackgroundWorkItemAsync(async _ =>
                        await telegramService.SendNotificationAsync(targetChatId, notificationText));
                }
                else
                {
                    _ = telegramService.SendNotificationAsync(targetChatId, notificationText);
                }
            }

            // 2. Email-сповіщення (якщо користувач офлайн і має email)
            if (conns.Count == 0 && receiver != null && !string.IsNullOrWhiteSpace(receiver.Email) && emailService != null && taskQueue != null)
            {
                var shortText = dto.Text.Trim();
                if (shortText.Length > 80) shortText = shortText.Substring(0, 77) + "...";
                var receiverEmail = receiver.Email;
                await taskQueue.QueueBackgroundWorkItemAsync(async _ =>
                {
                    var html = $@"
<div style=""font-family: Arial, sans-serif; max-width: 600px; margin: 0 auto; padding: 20px; border: 1px solid #e2e8f0; border-radius: 12px; background: #ffffff;"">
    <h3 style=""color: #0f172a; margin-top: 0;"">💬 Нове повідомлення на LoopMarket</h3>
    <p style=""color: #334155;"">Користувач <strong>{System.Net.WebUtility.HtmlEncode(senderName)}</strong> написав вам:</p>
    <div style=""background: #f1f5f9; border-left: 4px solid #10b981; padding: 12px 16px; margin: 16px 0; border-radius: 4px; font-style: italic; color: #1e293b;"">
        «{System.Net.WebUtility.HtmlEncode(shortText)}»
    </div>
    <div style=""text-align: center; margin-top: 24px;"">
        <a href=""https://loopmarket.in.ua/messages.html"" style=""background: #10b981; color: white; padding: 10px 20px; border-radius: 8px; text-decoration: none; font-weight: bold; display: inline-block;"">Відповісти в чаті</a>
    </div>
</div>";
                    await emailService.SendEmailAsync(receiverEmail, $"💬 Нове повідомлення від {senderName} на LoopMarket", html);
                });
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Помилка відправки сповіщення про повідомлення: {ex.Message}");
        }

        return Ok(new
        {
            id = msg.Id,
            senderId = msg.SenderId,
            receiverId = msg.ReceiverId,
            text = msg.Text,
            sentAt = msg.SentAt,
            isRead = msg.IsRead
        });
    }

    // Отримати історію повідомлень з підтримкою прогресивного завантаження

    [HttpGet("history/{partnerId}")]
    public async Task<IActionResult> GetMessageHistory(
        int partnerId,
        [FromQuery] int? limit = null,
        [FromQuery] int? beforeId = null,
        [FromQuery] int? afterId = null)
    {
        var userIdString = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdString, out int currentUserId)) return Unauthorized();

        var convQuery = _context.Messages
            .AsNoTracking()
            .Where(m => (m.SenderId == currentUserId && m.ReceiverId == partnerId) ||
                        (m.SenderId == partnerId && m.ReceiverId == currentUserId));

        if (afterId.HasValue)
        {
            var incremental = await convQuery
                .Where(m => m.Id > afterId.Value)
                .OrderBy(m => m.Id)
                .Take(100)
                .Select(m => new
                {
                    id = m.Id,
                    senderId = m.SenderId,
                    receiverId = m.ReceiverId,
                    text = m.Text,
                    sentAt = m.SentAt,
                    isRead = m.IsRead
                })
                .ToListAsync();

            return Ok(incremental);
        }

        if (limit.HasValue || beforeId.HasValue)
        {
            int pageSize = Math.Clamp(limit ?? 30, 1, 100);
            if (!beforeId.HasValue)
            {
                int totalCount = await convQuery.CountAsync();
                Response.Headers["X-Total-Count"] = totalCount.ToString();
            }

            var pageQuery = beforeId.HasValue
                ? convQuery.Where(m => m.Id < beforeId.Value)
                : convQuery;

            var descBatch = await pageQuery
                .OrderByDescending(m => m.Id)
                .Take(pageSize + 1)
                .Select(m => new
                {
                    id = m.Id,
                    senderId = m.SenderId,
                    receiverId = m.ReceiverId,
                    text = m.Text,
                    sentAt = m.SentAt,
                    isRead = m.IsRead
                })
                .ToListAsync();

            bool hasMore = descBatch.Count > pageSize;
            if (hasMore) descBatch.RemoveAt(descBatch.Count - 1);
            descBatch.Reverse();

            Response.Headers["X-Has-More"] = hasMore.ToString().ToLowerInvariant();
            return Ok(descBatch);
        }

        var messages = await convQuery
            .OrderBy(m => m.SentAt)
            .ThenBy(m => m.Id)
            .Select(m => new
            {
                id = m.Id,
                senderId = m.SenderId,
                receiverId = m.ReceiverId,
                text = m.Text,
                sentAt = m.SentAt,
                isRead = m.IsRead
            })
            .ToListAsync();

        Response.Headers["X-Total-Count"] = messages.Count.ToString();
        Response.Headers["X-Has-More"] = "false";
        return Ok(messages);
    }

    [HttpGet("dialogs")]
    public async Task<IActionResult> GetDialogs([FromQuery] int offset = 0, [FromQuery] int limit = 20)
    {
        try
        {
            var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!int.TryParse(userIdClaim, out int currentUserId)) return Unauthorized();

            int safeOffset = Math.Max(0, offset);
            int safeLimit = Math.Clamp(limit, 1, 100);

            var convoQuery = _context.Messages
                .AsNoTracking()
                .Where(m => m.SenderId == currentUserId || m.ReceiverId == currentUserId)
                .GroupBy(m => m.SenderId == currentUserId ? m.ReceiverId : m.SenderId)
                .Select(g => new
                {
                    PartnerId = g.Key,
                    LastMsgId = g.Max(m => m.Id)
                })
                .OrderByDescending(x => x.LastMsgId);

            int totalCount = await convoQuery.CountAsync();
            var pageEntries = await convoQuery
                .Skip(safeOffset)
                .Take(safeLimit)
                .ToListAsync();

            Response.Headers["X-Total-Count"] = totalCount.ToString();
            Response.Headers["X-Has-More"] = (safeOffset + pageEntries.Count < totalCount).ToString().ToLowerInvariant();

            if (!pageEntries.Any())
            {
                return Ok(new List<DialogDto>());
            }

            var pagePartnerIds = pageEntries.Select(x => x.PartnerId).ToList();
            var lastMsgIds = pageEntries.Select(x => x.LastMsgId).ToList();

            var lastMessages = await _context.Messages
                .AsNoTracking()
                .Where(m => lastMsgIds.Contains(m.Id))
                .ToDictionaryAsync(m => m.Id);

            var unreadMap = await _context.Messages
                .AsNoTracking()
                .Where(m => m.ReceiverId == currentUserId && !m.IsRead && pagePartnerIds.Contains(m.SenderId))
                .GroupBy(m => m.SenderId)
                .Select(g => new { PartnerId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.PartnerId, x => x.Count);

            var partners = await _context.Users
                .AsNoTracking()
                .Where(u => pagePartnerIds.Contains(u.Id))
                .Select(u => new
                {
                    u.Id,
                    u.FirstName,
                    u.LastName,
                    u.AvatarUrl,
                    u.PhoneNumber,
                    u.Role
                })
                .ToDictionaryAsync(u => u.Id);

            var dialogsList = new List<DialogDto>();

            foreach (var entry in pageEntries)
            {
                if (!partners.TryGetValue(entry.PartnerId, out var partner)) continue;

                lastMessages.TryGetValue(entry.LastMsgId, out var lastMessage);
                unreadMap.TryGetValue(entry.PartnerId, out int unreadCount);

                string snippet = "Немає повідомлень";
                if (lastMessage != null && !string.IsNullOrEmpty(lastMessage.Text))
                {
                    snippet = lastMessage.Text.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)
                        ? "📷 Фотографія"
                        : lastMessage.Text;
                }

                bool isSupport = partner.Id == 1 || partner.Role == UserRoles.Admin;
                dialogsList.Add(new DialogDto
                {
                    Id = partner.Id,
                    FirstName = isSupport ? "Служба підтримки" : partner.FirstName,
                    LastName = isSupport ? "LoopMarket 🛡️" : partner.LastName,
                    AvatarUrl = isSupport ? "/images/logo-badge.png" : partner.AvatarUrl,
                    PhoneNumber = isSupport ? null : PhoneNumberHelper.Normalize(partner.PhoneNumber),
                    LastMessage = snippet,
                    LastMessageTime = lastMessage?.SentAt ?? DateTime.MinValue,
                    IsWaiting = unreadCount > 0,
                    UnreadCount = unreadCount,
                    IsOfficialSupport = isSupport
                });
            }

            var sortedDialogs = dialogsList
                .OrderByDescending(d => d.LastMessageTime)
                .ToList();

            return Ok(sortedDialogs);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"❌ ПОМИЛКА В GetDialogs: {ex}");
            return StatusCode(500, new { message = "Внутрішня помилка сервера." });
        }
    }

    // Отримати кількість непрочитаних повідомлень
    [HttpGet("unread-count")]
    public async Task<IActionResult> GetUnreadCount()
    {
        var userIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userIdStr) || !int.TryParse(userIdStr, out int userId))
        {
            return Unauthorized();
        }

        var unreadCount = await _context.Messages
            .Where(m => m.ReceiverId == userId && !m.IsRead)
            .CountAsync();

        return Ok(new { count = unreadCount });
    }

    [HttpPost("mark-read/{partnerId}")]
    public async Task<IActionResult> MarkAsRead(int partnerId)
    {
        var userIdString = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdString, out int userId)) return Unauthorized();

        var unreadMessages = await _context.Messages
            .Where(m => m.SenderId == partnerId && m.ReceiverId == userId && !m.IsRead)
            .ToListAsync();

        if (unreadMessages.Any())
        {
            foreach (var msg in unreadMessages)
            {
                msg.IsRead = true;
            }
            await _context.SaveChangesAsync();
        }

        return Ok(new { success = true });
    }

    // ПОЗНАЧИТИ ВСІ ПОВІДОМЛЕННЯ ЯК ПРОЧИТАНІ
    [HttpPost("mark-all-read")]
    public async Task<IActionResult> MarkAllAsRead()
    {
        var userIdString = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdString, out int userId)) return Unauthorized();

        var unreadMessages = await _context.Messages
            .Where(m => m.ReceiverId == userId && !m.IsRead)
            .ToListAsync();

        if (unreadMessages.Any())
        {
            foreach (var msg in unreadMessages)
            {
                msg.IsRead = true;
            }
            await _context.SaveChangesAsync();
        }

        return Ok(new { success = true, markedCount = unreadMessages.Count });
    }

    // ==========================================
    // 🛡️ АДМІН-КОНСОЛЬ ПІДТРИМКИ ТА СПОРІВ
    // ==========================================

    [HttpGet("support/dialogs")]
    [Authorize(Roles = UserRoles.Admin)]
    public async Task<IActionResult> GetSupportDialogs()
    {
        try
        {
            const int supportUserId = 1;

            var userIds = await _context.Messages
                .Where(m => m.SenderId == supportUserId || m.ReceiverId == supportUserId)
                .Select(m => m.SenderId == supportUserId ? m.ReceiverId : m.SenderId)
                .Where(id => id != supportUserId)
                .Distinct()
                .ToListAsync();

            if (!userIds.Any())
            {
                return Ok(new List<object>());
            }

            var users = await _context.Users
                .Where(u => userIds.Contains(u.Id))
                .Select(u => new
                {
                    u.Id,
                    u.FirstName,
                    u.LastName,
                    u.AvatarUrl,
                    u.PhoneNumber,
                    u.Email,
                    u.Role
                })
                .ToDictionaryAsync(u => u.Id);

            var result = new List<object>();

            foreach (var uid in userIds)
            {
                if (!users.TryGetValue(uid, out var user)) continue;

                var lastMessage = await _context.Messages
                    .Where(m => (m.SenderId == uid && m.ReceiverId == supportUserId) ||
                                (m.SenderId == supportUserId && m.ReceiverId == uid))
                    .OrderByDescending(m => m.SentAt)
                    .FirstOrDefaultAsync();

                int unreadCount = await _context.Messages
                    .Where(m => m.SenderId == uid && m.ReceiverId == supportUserId && !m.IsRead)
                    .CountAsync();

                string snippet = "Немає повідомлень";
                if (lastMessage != null && !string.IsNullOrEmpty(lastMessage.Text))
                {
                    snippet = lastMessage.Text.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)
                        ? "📷 Фотографія"
                        : lastMessage.Text;
                }

                bool hasComplaints = await _context.Complaints
                    .AnyAsync(c => (c.ReporterId == uid || c.TargetUserId == uid) && c.Status == ComplaintStatus.Pending);

                result.Add(new
                {
                    Id = user.Id,
                    FirstName = user.FirstName,
                    LastName = user.LastName,
                    AvatarUrl = user.AvatarUrl,
                    PhoneNumber = PhoneNumberHelper.Normalize(user.PhoneNumber),
                    Email = user.Email,
                    Role = user.Role,
                    LastMessage = snippet,
                    LastMessageTime = lastMessage?.SentAt ?? DateTime.MinValue,
                    UnreadCount = unreadCount,
                    HasOpenDispute = hasComplaints
                });
            }

            var sorted = result
                .OrderByDescending(r => ((dynamic)r).LastMessageTime)
                .ToList();

            return Ok(sorted);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"❌ ПОМИЛКА В GetSupportDialogs: {ex}");
            return StatusCode(500, new { message = "Внутрішня помилка сервера." });
        }
    }

    [HttpGet("support/history/{userId}")]
    [Authorize(Roles = UserRoles.Admin)]
    public async Task<IActionResult> GetSupportHistory(int userId)
    {
        try
        {
            const int supportUserId = 1;

            var messages = await _context.Messages
                .Where(m => (m.SenderId == userId && m.ReceiverId == supportUserId) ||
                            (m.SenderId == supportUserId && m.ReceiverId == userId))
                .OrderBy(m => m.SentAt)
                .ToListAsync();

            var unread = messages.Where(m => m.SenderId == userId && m.ReceiverId == supportUserId && !m.IsRead).ToList();
            if (unread.Any())
            {
                foreach (var msg in unread)
                {
                    msg.IsRead = true;
                }
                await _context.SaveChangesAsync();
            }

            var targetUser = await _context.Users
                .Where(u => u.Id == userId)
                .Select(u => new
                {
                    u.Id,
                    u.FirstName,
                    u.LastName,
                    u.AvatarUrl,
                    u.PhoneNumber,
                    u.Email,
                    u.Role
                })
                .FirstOrDefaultAsync();

            return Ok(new
            {
                User = targetUser,
                Messages = messages
            });
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { message = "Внутрішня помилка сервера." });
        }
    }

    [HttpPost("support/reply")]
    [Authorize(Roles = UserRoles.Admin)]
    public async Task<IActionResult> ReplyAsSupport([FromBody] SupportReplyDto dto)
    {
        if (dto.ReceiverId <= 0 || string.IsNullOrWhiteSpace(dto.Text))
        {
            return BadRequest(new { message = "Одержувач та текст повідомлення є обов'язковими" });
        }

        const int supportUserId = 1;

        var receiver = await _context.Users.FindAsync(dto.ReceiverId);
        if (receiver == null)
        {
            return NotFound(new { message = "Користувача не знайдено" });
        }

        var message = new Message
        {
            SenderId = supportUserId,
            ReceiverId = dto.ReceiverId,
            Text = dto.Text.Trim(),
            SentAt = DateTime.UtcNow,
            IsRead = false
        };

        _context.Messages.Add(message);
        await _context.SaveChangesAsync();

        return Ok(new
        {
            success = true,
            messageId = message.Id,
            sentAt = message.SentAt
        });
    }

    // ВИДАЛЕННЯ ЧАТУ
    [HttpDelete("dialogs/{partnerId}")]
    public async Task<IActionResult> DeleteChat(int partnerId)
    {
        var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdClaim, out int currentUserId)) return Unauthorized();

        var messages = await _context.Messages
            .Where(m => (m.SenderId == currentUserId && m.ReceiverId == partnerId) ||
                        (m.SenderId == partnerId && m.ReceiverId == currentUserId))
            .ToListAsync();

        if (messages.Any())
        {
            _context.Messages.RemoveRange(messages);
            await _context.SaveChangesAsync();
        }

        return Ok();
    }
}

public class SendMessageDto
{
    public int ReceiverId { get; set; }
    public string Text { get; set; } = string.Empty;
}

public class DialogDto
{
    public int Id { get; set; }
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string? AvatarUrl { get; set; }
    public string? PhoneNumber { get; set; }
    public string LastMessage { get; set; } = string.Empty;
    public DateTime LastMessageTime { get; set; }
    public bool IsWaiting { get; set; }
    public int UnreadCount { get; set; }
    public bool IsOfficialSupport { get; set; }
}

public class SupportReplyDto
{
    public int ReceiverId { get; set; }
    public string Text { get; set; } = string.Empty;
    public string? ResolutionType { get; set; }
}

