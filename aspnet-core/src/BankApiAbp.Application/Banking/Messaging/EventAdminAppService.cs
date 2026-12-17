using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace BankApiAbp.Banking.Messaging;

// Inbox mesajlarını listeleme ve yeniden kuyruğa alma sadece yetkili personele açık.
[Authorize(BankingPermissions.Events.Manage)]
public class EventAdminAppService : ApplicationService, IEventAdminAppService
{
    private readonly IRepository<InboxMessage, Guid> _inboxRepository;
    private readonly IInboxManager _inboxManager;
    private readonly IInboxEventDispatcher _dispatcher;
    private readonly IUnitOfWorkManager _unitOfWorkManager;

    public EventAdminAppService(
        IRepository<InboxMessage, Guid> inboxRepository,
        IInboxManager inboxManager,
        IInboxEventDispatcher dispatcher,
        IUnitOfWorkManager unitOfWorkManager)
    {
        _inboxRepository = inboxRepository;
        _inboxManager = inboxManager;
        _dispatcher = dispatcher;
        _unitOfWorkManager = unitOfWorkManager;
    }

    public async Task<List<InboxMessageDto>> GetRetryableInboxMessagesAsync()
    {
        using (var uow = _unitOfWorkManager.Begin(requiresNew: true))
        {
            // Dizi yerine List: C# 14'te dizi.Contains() Span overload'una bağlanır ve
            // EF Core 9 bu sorguyu SQL'e çeviremez (.NET 10 SDK ile derlenince 500).
            var statuses = new List<string>
            {
                InboxMessageStatus.Failed,
                InboxMessageStatus.Retrying,
                InboxMessageStatus.DeadLettered
            };

            var items = await _inboxRepository.GetListAsync(x => statuses.Contains(x.Status));

            var list = items
                .OrderByDescending(x => x.LastAttemptTime)
                .Select(x => new InboxMessageDto
                {
                    Id = x.Id,
                    EventId = x.EventId,
                    EventName = x.EventName,
                    ConsumerName = x.ConsumerName,
                    Status = x.Status,
                    RetryCount = x.RetryCount,
                    MaxRetryCount = x.MaxRetryCount,
                    LastAttemptTime = x.LastAttemptTime,
                    NextRetryTime = x.NextRetryTime,
                    ProcessedAt = x.ProcessedAt,
                    Error = x.Error,
                    LastErrorCode = x.LastErrorCode,
                    DeadLetteredAt = x.DeadLetteredAt,
                    DeadLetterReason = x.DeadLetterReason
                })
                .ToList();

            await uow.CompleteAsync();
            return list;
        }
    }

    public async Task RetryInboxMessageAsync(Guid inboxMessageId)
    {
        using (var uow = _unitOfWorkManager.Begin(requiresNew: true))
        {
            var inboxMessage = await _inboxRepository.GetAsync(inboxMessageId);

            if (inboxMessage.Status != InboxMessageStatus.Failed &&
                inboxMessage.Status != InboxMessageStatus.Retrying &&
                inboxMessage.Status != InboxMessageStatus.DeadLettered)
            {
                throw new BusinessException(
                    message: $"Inbox message is not retryable. Current status: {inboxMessage.Status}");
            }

            await _inboxManager.RequeueAsync(inboxMessageId);
            await uow.CompleteAsync();
        }

        try
        {
            await _dispatcher.DispatchAsync(inboxMessageId);
        }
        catch (Exception ex)
        {
            // Hata kaydedilmezse mesaj Pending kalır ve durumu yanıltıcı olur.
            await _inboxManager.MarkFailedAsync(inboxMessageId, ex.Message, ex.GetType().Name);
            throw;
        }
    }
}