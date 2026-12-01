#requires -Version 7.4

$password = Read-Host 'Enter the elevated video deletion password' -MaskInput
if ($password.Length -lt 16 -or $password.Length -gt 256) {
    throw 'Choose a password between 16 and 256 characters.'
}
if ($password -cne (Read-Host 'Confirm the password' -MaskInput)) {
    throw 'The passwords did not match.'
}

# ASP.NET Identity v3 format with PBKDF2-HMAC-SHA512, matching PasswordService.
$iterations = 210000
$salt = [System.Security.Cryptography.RandomNumberGenerator]::GetBytes(16)
$subkey = [System.Security.Cryptography.Rfc2898DeriveBytes]::Pbkdf2(
    $password, $salt, $iterations, [System.Security.Cryptography.HashAlgorithmName]::SHA512, 32)
$password = $null
$payload = [byte[]]::new(13 + $salt.Length + $subkey.Length)
$payload[0] = 1
[Array]::Copy([BitConverter]::GetBytes([System.Net.IPAddress]::HostToNetworkOrder(2)), 0, $payload, 1, 4)
[Array]::Copy([BitConverter]::GetBytes([System.Net.IPAddress]::HostToNetworkOrder($iterations)), 0, $payload, 5, 4)
[Array]::Copy([BitConverter]::GetBytes([System.Net.IPAddress]::HostToNetworkOrder($salt.Length)), 0, $payload, 9, 4)
[Array]::Copy($salt, 0, $payload, 13, $salt.Length)
[Array]::Copy($subkey, 0, $payload, 13 + $salt.Length, $subkey.Length)
[Convert]::ToBase64String($payload)
