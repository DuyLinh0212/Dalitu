#requires -Version 5.1

function Read-Password([string]$Prompt) {
    $secret = Read-Host $Prompt -AsSecureString
    try {
        [System.Net.NetworkCredential]::new('', $secret).Password
    }
    finally {
        $secret.Dispose()
    }
}
$iterations = 210000
$salt = [byte[]]::new(16)
$password = Read-Password 'Enter the elevated video deletion password'
$random = [System.Security.Cryptography.RandomNumberGenerator]::Create()
$derivation = $null
try {
    if ($password.Length -lt 16 -or $password.Length -gt 256) {
        throw 'Choose a password between 16 and 256 characters.'
    }
    if ($password -cne (Read-Password 'Confirm the password')) {
        throw 'The passwords did not match.'
    }

    # ASP.NET Identity v3 uses PBKDF2-HMAC-SHA512, matching PasswordService.
    $random.GetBytes($salt)
    $derivation = [System.Security.Cryptography.Rfc2898DeriveBytes]::new(
        $password, $salt, $iterations, [System.Security.Cryptography.HashAlgorithmName]::SHA512)
    $subkey = $derivation.GetBytes(32)
}
finally {
    $password = $null
    if ($null -ne $derivation) { $derivation.Dispose() }
    $random.Dispose()
}

$payload = [byte[]]::new(13 + $salt.Length + $subkey.Length)
$payload[0] = 1
[Array]::Copy([BitConverter]::GetBytes([System.Net.IPAddress]::HostToNetworkOrder(2)), 0, $payload, 1, 4)
[Array]::Copy([BitConverter]::GetBytes([System.Net.IPAddress]::HostToNetworkOrder($iterations)), 0, $payload, 5, 4)
[Array]::Copy([BitConverter]::GetBytes([System.Net.IPAddress]::HostToNetworkOrder($salt.Length)), 0, $payload, 9, 4)
[Array]::Copy($salt, 0, $payload, 13, $salt.Length)
[Array]::Copy($subkey, 0, $payload, 13 + $salt.Length, $subkey.Length)
[Convert]::ToBase64String($payload)
