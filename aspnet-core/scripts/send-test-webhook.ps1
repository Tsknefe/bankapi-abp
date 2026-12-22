# Ödeme sağlayıcısını taklit eder: imzalı bir webhook gönderir.
# Windows PowerShell 5.1 ve PowerShell 7 ile çalışır.
#
# Örnek (Docker ile çalışan API):
#   .\send-test-webhook.ps1 -TopUpId <id> -Amount 250.00
# Örnek (dotnet run ile çalışan API):
#   .\send-test-webhook.ps1 -TopUpId <id> -Amount 250.00 -BaseUrl https://localhost:44389
# Başarısız ödeme:
#   .\send-test-webhook.ps1 -TopUpId <id> -Type payment.failed

param(
    [Parameter(Mandatory = $true)] [Guid]   $TopUpId,
    [decimal] $Amount = 0,
    [ValidateSet("payment.succeeded", "payment.failed")] [string] $Type = "payment.succeeded",
    [string] $BaseUrl = "http://localhost:8080",
    [string] $Provider = "demo",
    [string] $Secret = "local-dev-webhook-secret",
    [string] $EventId = ("evt_" + [Guid]::NewGuid().ToString("N"))
)

$ErrorActionPreference = "Stop"

if ($Type -eq "payment.succeeded" -and $Amount -le 0) {
    throw "payment.succeeded için -Amount gerekli (yükleme talebindeki tutarla aynı olmalı)."
}

$payload = [ordered]@{
    eventId   = $EventId
    type      = $Type
    topUpId   = $TopUpId.ToString()
    paymentId = "pay_" + [Guid]::NewGuid().ToString("N")
}
if ($Type -eq "payment.succeeded") {
    $payload.amount   = $Amount
    $payload.currency = "TRY"
} else {
    $payload.failureReason = "card_declined"
}

# Ondalık ayırıcı kültürden bağımsız nokta olsun.
$culture = [System.Globalization.CultureInfo]::InvariantCulture
[System.Threading.Thread]::CurrentThread.CurrentCulture = $culture
$body = $payload | ConvertTo-Json -Compress

$timestamp = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$hmac = New-Object System.Security.Cryptography.HMACSHA256
$hmac.Key = [System.Text.Encoding]::UTF8.GetBytes($Secret)
$hash = $hmac.ComputeHash([System.Text.Encoding]::UTF8.GetBytes("$timestamp.$body"))
$signature = -join ($hash | ForEach-Object { $_.ToString("x2") })

Write-Host "POST $BaseUrl/api/payments/webhooks/$Provider"
Write-Host "Body: $body"

$response = Invoke-WebRequest -UseBasicParsing -Method Post `
    -Uri "$BaseUrl/api/payments/webhooks/$Provider" `
    -ContentType "application/json" `
    -Headers @{ "X-Bank-Signature" = "t=$timestamp,v1=$signature" } `
    -Body ([System.Text.Encoding]::UTF8.GetBytes($body))

Write-Host "HTTP $($response.StatusCode): $($response.Content)"
Write-Host "Aynı olayı tekrar göndermek için: -EventId $EventId"
