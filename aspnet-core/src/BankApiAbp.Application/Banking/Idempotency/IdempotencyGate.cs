using System;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Uow;
using BankApiAbp.EntityFrameworkCore;

namespace BankApiAbp.Banking;

public class IdempotencyGate : ITransientDependency
{
    // Bu süreden uzun "Processing" kalan kayıt (ör. süreç çöktü, commit başarısız)
    // aynı istekle yeniden denenebilir.
    private static readonly TimeSpan ProcessingTimeout = TimeSpan.FromMinutes(2);

    private readonly IRepository<BankingIdempotencyRecord, Guid> _repo;
    private readonly IUnitOfWorkManager _uow;
    private readonly IDbContextProvider<BankApiAbpDbContext> _dbContextProvider;

    public IdempotencyGate(
        IRepository<BankingIdempotencyRecord, Guid> repo,
        IUnitOfWorkManager uow,
        IDbContextProvider<BankApiAbpDbContext> dbContextProvider)
    {
        _repo = repo;
        _uow = uow;
        _dbContextProvider = dbContextProvider;
    }

    public async Task<(bool IsDuplicate, BankingIdempotencyRecord Record)> TryBeginAsync(
        Guid userId,
        string operation,
        string key,
        string? requestHash)
    {
        var rec = new BankingIdempotencyRecord(
            Guid.NewGuid(),
            userId,
            operation,
            key,
            requestHash
        );

        var now = DateTime.UtcNow;

        using var uow = _uow.Begin(requiresNew: true, isTransactional: false);

        var dbContext = await _dbContextProvider.GetDbContextAsync();

        var sql = """
                  INSERT INTO "BankingIdempotencyRecords"
                  (
                      "Id",
                      "ConcurrencyStamp",
                      "CreationTime",
                      "CreatorId",
                      "ErrorMessage",
                      "ExtraProperties",
                      "IdempotencyKey",
                      "LastModificationTime",
                      "LastModifierId",
                      "Operation",
                      "RequestHash",
                      "ResponseJson",
                      "ResponseStatusCode",
                      "Status",
                      "UserId"
                  )
                  VALUES
                  (
                      @id,
                      @concurrencyStamp,
                      @creationTime,
                      @creatorId,
                      @errorMessage,
                      @extraProperties,
                      @idempotencyKey,
                      @lastModificationTime,
                      @lastModifierId,
                      @operation,
                      @requestHash,
                      @responseJson,
                      @responseStatusCode,
                      @status,
                      @userId
                  )
                  ON CONFLICT ("UserId", "Operation", "IdempotencyKey")
                  DO NOTHING;
                  """;

        var affected = await dbContext.Database.ExecuteSqlRawAsync(
            sql,
            new NpgsqlParameter("id", rec.Id),
            new NpgsqlParameter("concurrencyStamp", rec.ConcurrencyStamp ?? string.Empty),
            new NpgsqlParameter("creationTime", now),
            new NpgsqlParameter("creatorId", rec.CreatorId ?? (object)DBNull.Value),
            new NpgsqlParameter("errorMessage", rec.ErrorMessage ?? (object)DBNull.Value),
            new NpgsqlParameter("extraProperties",JsonSerializer.Serialize(rec.ExtraProperties)),
            new NpgsqlParameter("idempotencyKey", rec.IdempotencyKey),
            new NpgsqlParameter("lastModificationTime", now),
            new NpgsqlParameter("lastModifierId", rec.LastModifierId ?? (object)DBNull.Value),
            new NpgsqlParameter("operation", rec.Operation),
            new NpgsqlParameter("requestHash", rec.RequestHash ?? (object)DBNull.Value),
            new NpgsqlParameter("responseJson", rec.ResponseJson ?? (object)DBNull.Value),
            new NpgsqlParameter("responseStatusCode",rec.ResponseStatusCode ?? (object)DBNull.Value),
            new NpgsqlParameter("status", rec.Status),
            new NpgsqlParameter("userId", rec.UserId)
        );

        await uow.CompleteAsync();

        if (affected > 0)
        {
            return (false, rec);
        }

        var existing = await FindExistingAsync(userId, operation, key);

        if (existing == null)
        {
            throw new BusinessException("IDEMPOTENCY_RECORD_NOT_FOUND")
                .WithData("message", "Idempotency kaydı bekleniyordu ancak bulunamadı.");
        }

        // Aynı anahtar farklı bir istekle kullanılamaz. Bu kontrol burada yapılınca
        // tüm işlemler (kart harcaması, kart ödemesi dahil) aynı kurala uyar.
        if (!string.Equals(existing.RequestHash, requestHash, StringComparison.Ordinal))
        {
            throw new BusinessException("IDEMPOTENCY_KEY_REUSE_WITH_DIFFERENT_PAYLOAD")
                .WithData("message", "Aynı Idempotency-Key farklı istek gövdesi ile kullanılamaz.");
        }

        // Başarısız olmuş ya da yarıda kalmış (süresi geçmiş Processing) bir kayıt
        // aynı istekle yeniden denenebilir. Başarısız işlemde para hareketi geri
        // alındığı için tekrar çalıştırmak güvenlidir.
        if (existing.Status != "Completed" && await TryTakeOverAsync(existing.Id, requestHash))
        {
            var takenOver = await FindExistingAsync(userId, operation, key);
            if (takenOver != null)
                return (false, takenOver);
        }

        return (true, existing);
    }

    private async Task<bool> TryTakeOverAsync(Guid recordId, string? requestHash)
    {
        var now = DateTime.UtcNow;
        var staleBefore = now - ProcessingTimeout;

        using var uow = _uow.Begin(requiresNew: true, isTransactional: false);
        var dbContext = await _dbContextProvider.GetDbContextAsync();

        // Tek bir UPDATE ile koşullu devralma: aynı anda iki istek gelirse
        // sadece biri satırı günceller, diğeri "işleniyor" cevabı alır.
        var affected = await dbContext.Database.ExecuteSqlRawAsync(
            """
            UPDATE "BankingIdempotencyRecords"
            SET "Status" = 'Processing',
                "ErrorMessage" = NULL,
                "LastModificationTime" = @now
            WHERE "Id" = @id
              AND "RequestHash" IS NOT DISTINCT FROM @requestHash
              AND (
                    "Status" = 'Failed'
                 OR ("Status" = 'Processing'
                     AND COALESCE("LastModificationTime", "CreationTime") < @staleBefore)
              );
            """,
            new NpgsqlParameter("now", now),
            new NpgsqlParameter("id", recordId),
            new NpgsqlParameter("requestHash", (object?)requestHash ?? DBNull.Value),
            new NpgsqlParameter("staleBefore", staleBefore));

        await uow.CompleteAsync();
        return affected == 1;
    }

    public Task<string> GetOrThrowDuplicateResponseAsync(BankingIdempotencyRecord existing)
    {
        if (existing.Status == "Completed" && existing.ResponseJson != null)
            return Task.FromResult(existing.ResponseJson);

        throw new BusinessException("IDEMPOTENCY_IN_PROGRESS")
            .WithData("message", "This request is already being processed. Please retry.");
    }

    public async Task CompleteAsync(
        BankingIdempotencyRecord rec,
        object responseDto,
        int statusCode = 200)
    {
        var json = JsonSerializer.Serialize(responseDto);
        rec.MarkCompleted(statusCode, json);
        await _repo.UpdateAsync(rec, autoSave: true);
    }

    // FailAsync çağrıldıktan sonra exception yeniden fırlatılır ve isteğin ana
    // transaction'ı geri alınır. Kayıt o transaction içinde güncellenirse "Failed"
    // durumu da geri alınır ve kayıt sonsuza kadar "Processing" kalır. Bu yüzden
    // güncelleme ayrı bir unit of work içinde, doğrudan SQL ile yapılır.
    public async Task FailAsync(BankingIdempotencyRecord rec, Exception ex)
    {
        rec.MarkFailed(ex.Message);

        var message = ex.Message.Length > 1000 ? ex.Message[..1000] : ex.Message;

        using var uow = _uow.Begin(requiresNew: true, isTransactional: false);
        var dbContext = await _dbContextProvider.GetDbContextAsync();

        await dbContext.Database.ExecuteSqlRawAsync(
            """
            UPDATE "BankingIdempotencyRecords"
            SET "Status" = 'Failed',
                "ErrorMessage" = @error,
                "LastModificationTime" = @now
            WHERE "Id" = @id AND "Status" = 'Processing';
            """,
            new NpgsqlParameter("error", message),
            new NpgsqlParameter("now", DateTime.UtcNow),
            new NpgsqlParameter("id", rec.Id));

        await uow.CompleteAsync();
    }

    private async Task<BankingIdempotencyRecord?> FindExistingAsync(
        Guid userId,
        string operation,
        string key)
    {
        using var uow = _uow.Begin(requiresNew: true, isTransactional: false);

        var existing = await _repo.FirstOrDefaultAsync(
            x => x.UserId == userId
              && x.Operation == operation
              && x.IdempotencyKey == key
        );

        await uow.CompleteAsync();
        return existing;
    }
}