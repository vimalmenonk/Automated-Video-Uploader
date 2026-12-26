param(
    [Parameter(Mandatory = $true, Position = 0)]
    [ValidateSet("create", "list", "get", "revoke", "restore", "reset")]
    [string]$Action,

    [string]$Buyer = "Direct Buyer",
    [string]$Key = "",
    [int]$MaxChannels = 1,
    [int]$Days = 0,
    [string]$ServerUrl = $env:YT_AUTH_ADMIN_URL,
    [string]$AdminSecret = $env:YT_AUTH_ADMIN_SECRET
)

if ([string]::IsNullOrWhiteSpace($ServerUrl)) {
    $ServerUrl = Read-Host "Enter your Cloudflare Worker URL (e.g. https://youtube-shorts-auth-broker.you.workers.dev)"
}
$ServerUrl = $ServerUrl.Trim().TrimEnd("/")

if ([string]::IsNullOrWhiteSpace($AdminSecret)) {
    $sec = Read-Host "Enter your ADMIN_SECRET" -AsSecureString
    $AdminSecret = [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($sec))
}

$Headers = @{
    "Authorization" = "Bearer $AdminSecret"
    "Content-Type"  = "application/json"
}

try {
    switch ($Action) {
        "create" {
            $body = @{
                buyer         = $Buyer
                maxChannels   = $MaxChannels
                expiresInDays = $Days
            }
            if (-not [string]::IsNullOrWhiteSpace($Key)) {
                $body["customKey"] = $Key
            }
            $resp = Invoke-RestMethod -Method Post -Uri "$ServerUrl/admin/licenses/create" -Headers $Headers -Body ($body | ConvertTo-Json)
            Write-Host ""
            Write-Host "CREATED LICENSE KEY: $($resp.license.licenseKey)" -ForegroundColor Green
            Write-Host "Buyer       : $($resp.license.buyer)"
            Write-Host "Max Channels: $($resp.license.maxChannels)"
            Write-Host "Expires     : $(if ($resp.license.expiresAt) { $resp.license.expiresAt } else { 'Never (Lifetime)' })"
        }
        "list" {
            $resp = Invoke-RestMethod -Method Get -Uri "$ServerUrl/admin/licenses/list" -Headers $Headers
            Write-Host ""
            Write-Host "Total licenses: $($resp.count)" -ForegroundColor Cyan
            $resp.licenses | ForEach-Object {
                [PSCustomObject]@{
                    Key      = $_.licenseKey
                    Buyer    = $_.buyer
                    Active   = $_.active
                    Channels = "$($_.boundChannels.Count)/$($_.maxChannels)"
                    Expires  = if ($_.expiresAt) { $_.expiresAt } else { "Lifetime" }
                    LastUsed = if ($_.lastUsedAt) { $_.lastUsedAt } else { "-" }
                }
            } | Format-Table -AutoSize
        }
        "get" {
            if ([string]::IsNullOrWhiteSpace($Key)) { throw "Pass -Key YTS-XXXX-XXXX-XXXX" }
            $resp = Invoke-RestMethod -Method Get -Uri "$ServerUrl/admin/licenses/get?key=$([Uri]::EscapeDataString($Key))" -Headers $Headers
            $resp.license | ConvertTo-Json -Depth 5
        }
        "revoke" {
            if ([string]::IsNullOrWhiteSpace($Key)) { throw "Pass -Key YTS-XXXX-XXXX-XXXX" }
            $resp = Invoke-RestMethod -Method Post -Uri "$ServerUrl/admin/licenses/revoke" -Headers $Headers -Body (@{ licenseKey = $Key } | ConvertTo-Json)
            Write-Host "REVOKED: $($resp.license.licenseKey) (active=$($resp.license.active))" -ForegroundColor Yellow
        }
        "restore" {
            if ([string]::IsNullOrWhiteSpace($Key)) { throw "Pass -Key YTS-XXXX-XXXX-XXXX" }
            $resp = Invoke-RestMethod -Method Post -Uri "$ServerUrl/admin/licenses/restore" -Headers $Headers -Body (@{ licenseKey = $Key } | ConvertTo-Json)
            Write-Host "RESTORED: $($resp.license.licenseKey) (active=$($resp.license.active))" -ForegroundColor Green
        }
        "reset" {
            if ([string]::IsNullOrWhiteSpace($Key)) { throw "Pass -Key YTS-XXXX-XXXX-XXXX" }
            $resp = Invoke-RestMethod -Method Post -Uri "$ServerUrl/admin/licenses/reset-channels" -Headers $Headers -Body (@{ licenseKey = $Key } | ConvertTo-Json)
            Write-Host "CHANNELS RESET: $($resp.license.licenseKey) (bound=0/$($resp.license.maxChannels))" -ForegroundColor Cyan
        }
    }
}
catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    if ($_.ErrorDetails.Message) {
        Write-Host $_.ErrorDetails.Message -ForegroundColor Red
    }
    exit 1
}
