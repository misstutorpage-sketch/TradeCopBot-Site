using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using File = System.IO.File;

var builder = WebApplication.CreateBuilder(args);
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
});

var app = builder.Build();

var portal = builder.Configuration.GetSection("Portal");
var webRoot = app.Environment.WebRootPath ?? Path.Combine(Environment.CurrentDirectory, "wwwroot");

string Resolve(string key, string fallback)
{
    var value = portal[key];
    if (string.IsNullOrWhiteSpace(value)) value = fallback;
    return Path.IsPathRooted(value) ? value : Path.GetFullPath(value, Environment.CurrentDirectory);
}

var dataPath = Resolve("DataPath", "data/users.json");
var catalogPath = Resolve("BrokerCatalogPath", "BrokerCatalog.json");
var userPackageZip = Resolve("UserPackageZip", Path.Combine(webRoot, "downloads", "TradeCopBot-2.5.0-user-win-x64.zip"));
var publicBaseUrl = portal["PublicBaseUrl"] ?? "https://tradecop.ai";

// Paystack is a Stripe company. It supports Kenya M-PESA (STK push) plus
// local and international debit/credit cards; Stripe Kenya does not list M-PESA.
var paystackSecretKey = Environment.GetEnvironmentVariable("PAYSTACK_SECRET_KEY");
var paystackWebhookSecret = Environment.GetEnvironmentVariable("PAYSTACK_WEBHOOK_SECRET");
var priceMinor = int.TryParse(Environment.GetEnvironmentVariable("TRADECOP_PRICE_MINOR"), out var parsedPrice) ? parsedPrice : 490000; // KES 4,900
var currency = Environment.GetEnvironmentVariable("TRADECOP_CURRENCY") ?? "KES";

using var paystackHttp = new HttpClient { BaseAddress = new Uri("https://api.paystack.co/") };
paystackHttp.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
paystackHttp.Timeout = TimeSpan.FromSeconds(30);

Directory.CreateDirectory(Path.GetDirectoryName(dataPath)!);

var gate = new SemaphoreSlim(1, 1);
var jsonReadOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
var jsonWriteOptions = new JsonSerializerOptions { WriteIndented = true };

var brokerProfiles = JsonSerializer.Deserialize<List<BrokerProfile>>(File.ReadAllText(catalogPath), jsonReadOptions)
    ?? throw new InvalidOperationException("Broker catalog is empty.");

List<UserRecord> LoadUsers()
{
    if (!File.Exists(dataPath)) return new List<UserRecord>();
    var text = File.ReadAllText(dataPath);
    if (string.IsNullOrWhiteSpace(text)) return new List<UserRecord>();
    return JsonSerializer.Deserialize<List<UserRecord>>(text, jsonReadOptions) ?? new List<UserRecord>();
}

void SaveUsers(List<UserRecord> users)
{
    var tmp = dataPath + ".tmp";
    File.WriteAllText(tmp, JsonSerializer.Serialize(users, jsonWriteOptions));
    File.Move(tmp, dataPath, true);
}

static string NewToken()
{
    var bytes = RandomNumberGenerator.GetBytes(12);
    return "tcb-" + Convert.ToHexString(bytes).ToLowerInvariant();
}

static string HashToken(string token)
{
    return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();
}

static bool IsSha512Hex(string? value)
{
    if (value is null || value.Length != 128) return false;
    foreach (var ch in value) if (!Uri.IsHexDigit(ch)) return false;
    return true;
}

static bool FixedTimeHexEqual(string expectedLowerHex, string receivedHex)
{
    if (!IsSha512Hex(receivedHex)) return false;
    var expected = Encoding.ASCII.GetBytes(expectedLowerHex);
    var received = Encoding.ASCII.GetBytes(receivedHex.ToLowerInvariant());
    return CryptographicOperations.FixedTimeEquals(expected, received);
}

static bool VerifyPaystackSignature(
    byte[] rawBody,
    string? newHeader,
    string? legacyHeader,
    string? webhookSecret,
    string? secretKey)
{
    // New format: Paystack-Signature: t=<unix>,v1=<kid>:<hex>
    if (!string.IsNullOrWhiteSpace(newHeader) && newHeader.Contains("v1=", StringComparison.Ordinal)
        && !string.IsNullOrWhiteSpace(webhookSecret))
    {
        long signedAt = 0;
        var signatures = new List<string>();

        foreach (var part in newHeader.Split(','))
        {
            var item = part.Trim();
            if (item.StartsWith("t=", StringComparison.Ordinal))
            {
                if (!long.TryParse(item[2..], out signedAt)) return false;
            }
            else if (item.StartsWith("v1=", StringComparison.Ordinal))
            {
                var value = item[3..];
                var colon = value.IndexOf(':');
                if (colon > 0) signatures.Add(value[(colon + 1)..]);
            }
        }

        if (signedAt <= 0 || signatures.Count == 0) return false;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (Math.Abs(now - signedAt) > 300) return false;

        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA512, Encoding.UTF8.GetBytes(webhookSecret));
        hmac.AppendData(Encoding.UTF8.GetBytes($"{signedAt}."));
        hmac.AppendData(rawBody);
        var expected = Convert.ToHexString(hmac.GetHashAndReset()).ToLowerInvariant();

        foreach (var sig in signatures)
            if (FixedTimeHexEqual(expected, sig)) return true;

        return false;
    }

    // Deprecated fallback: X-Paystack-Signature = HMAC-SHA512(raw body, secret key)
    if (!string.IsNullOrWhiteSpace(legacyHeader) && !string.IsNullOrWhiteSpace(secretKey))
    {
        var expected = Convert.ToHexString(HMACSHA512.HashData(Encoding.UTF8.GetBytes(secretKey), rawBody)).ToLowerInvariant();
        return FixedTimeHexEqual(expected, legacyHeader);
    }

    return false;
}

static string? UserIdFromReference(string? reference)
{
    if (string.IsNullOrWhiteSpace(reference)) return null;
    const string prefix = "TCB-";
    if (!reference.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;

    var rest = reference[prefix.Length..];
    var lastDash = rest.LastIndexOf('-');
    return lastDash > 0 ? rest[..lastDash] : null;
}

static string? UserIdFromPaystackData(JsonElement data)
{
    if (data.ValueKind != JsonValueKind.Object) return null;

    if (data.TryGetProperty("metadata", out var metadata))
    {
        if (metadata.ValueKind == JsonValueKind.Object &&
            metadata.TryGetProperty("userId", out var objUid) &&
            objUid.ValueKind == JsonValueKind.String)
        {
            return objUid.GetString();
        }

        if (metadata.ValueKind == JsonValueKind.String)
        {
            var text = metadata.GetString();
            if (!string.IsNullOrWhiteSpace(text))
            {
                try
                {
                    using var doc = JsonDocument.Parse(text);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                        doc.RootElement.TryGetProperty("userId", out var strUid) &&
                        strUid.ValueKind == JsonValueKind.String)
                    {
                        return strUid.GetString();
                    }
                }
                catch (JsonException) { }
            }
        }
    }

    if (data.TryGetProperty("reference", out var reference) && reference.ValueKind == JsonValueKind.String)
        return UserIdFromReference(reference.GetString());

    return null;
}

static async Task<(int ExitCode, string Output, string Error)> RunToolAsync(string exe, IEnumerable<string> args)
{
    var psi = new ProcessStartInfo
    {
        FileName = exe,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        CreateNoWindow = true
    };
    foreach (var a in args) psi.ArgumentList.Add(a);
    using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Could not start LicenseTool.");
    var outTask = proc.StandardOutput.ReadToEndAsync();
    var errTask = proc.StandardError.ReadToEndAsync();
    await proc.WaitForExitAsync();
    return (proc.ExitCode, await outTask, await errTask);
}

async Task<byte[]> BuildPackageAsync(UserRecord user, BrokerProfile broker)
{
    var licenseTool = portal["LicenseTool"];
    var privateKey = portal["PrivateKey"];
    var ownerToken = portal["OwnerToken"];
    if (string.IsNullOrWhiteSpace(licenseTool) || string.IsNullOrWhiteSpace(privateKey) || string.IsNullOrWhiteSpace(ownerToken))
        throw new InvalidOperationException("Portal secrets are not configured. Set TRADECOP_LICENSE_TOOL, TRADECOP_PRIVATE_KEY and TRADECOP_OWNER_TOKEN.");
    if (!File.Exists(licenseTool)) throw new InvalidOperationException("LicenseTool not found at configured path.");
    if (!File.Exists(privateKey)) throw new InvalidOperationException("Private key not found at configured path.");
    if (!File.Exists(userPackageZip)) throw new InvalidOperationException("User package ZIP not found at configured path.");

    var work = Path.Combine(Path.GetTempPath(), "tradcop-portal-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(work);
    try
    {
        ZipFile.ExtractToDirectory(userPackageZip, work, true);

        var licensePath = Path.Combine(work, "license.json");
        var policyPath = Path.Combine(work, "policy.json");

        var issue = await RunToolAsync(licenseTool, new[]
        {
            "issue", "--licensee", user.Name, "--devices", user.Fingerprint, "--days", "365",
            "--features", "broker.paper,broker.crypto,broker.ib,broker.mt5,control.local,control.remote",
            "--key", privateKey, "--out", licensePath
        });
        if (issue.ExitCode != 0) throw new InvalidOperationException("License issue failed: " + issue.Error);

        var policyArgs = new List<string>
        {
            "issue-policy", "--id", user.Id, "--brokers", "paper,crypto,ib,mt5",
            "--symbols", broker.Symbols, "--max-qty", "0.05", "--max-loss", "100",
            "--sessions", "all", "--control-token", user.Token, "--owner-token", ownerToken,
            "--allow-remote"
        };
        if (user.Paid) policyArgs.Add("--payment-activated");
        policyArgs.AddRange(new[] { "--key", privateKey, "--out", policyPath });

        var policyRun = await RunToolAsync(licenseTool, policyArgs);
        if (policyRun.ExitCode != 0) throw new InvalidOperationException("Policy issue failed: " + policyRun.Error);

        var setupRun = await RunToolAsync(licenseTool, new[]
        {
            "setup-link", "--url", publicBaseUrl.TrimEnd('/') + "/mobile", "--token", user.Token,
            "--profile", broker.Profile, "--symbol", broker.Symbol
        });
        if (setupRun.ExitCode != 0) throw new InvalidOperationException("Setup link failed: " + setupRun.Error);
        await File.WriteAllTextAsync(Path.Combine(work, "SETUP-LINK.txt"), setupRun.Output.Trim());

        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            foreach (var file in Directory.EnumerateFiles(work, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(work, file).Replace(Path.DirectorySeparatorChar, '/');
                var entry = archive.CreateEntry(rel, CompressionLevel.Optimal);
                await using var dest = entry.Open();
                await using var src = File.OpenRead(file);
                await src.CopyToAsync(dest);
            }
        }
        return ms.ToArray();
    }
    finally
    {
        try { Directory.Delete(work, true); } catch { }
    }
}

async Task<(bool Ok, string? Error, string? UserId)> VerifyPaystackTransactionAsync(string reference)
{
    if (string.IsNullOrWhiteSpace(paystackSecretKey))
        return (false, "Paystack is not configured. Set PAYSTACK_SECRET_KEY.", null);

    try
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "transaction/verify/" + Uri.EscapeDataString(reference));
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + paystackSecretKey);

        using var response = await paystackHttp.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        if (!response.IsSuccessStatusCode || !root.TryGetProperty("status", out var apiStatus) || !apiStatus.GetBoolean())
        {
            var message = root.TryGetProperty("message", out var m) ? m.GetString() : "Paystack verification failed.";
            return (false, message, null);
        }

        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            return (false, "Paystack returned no transaction data.", null);

        var txStatus = data.TryGetProperty("status", out var s) ? s.GetString() : null;
        if (!string.Equals(txStatus, "success", StringComparison.OrdinalIgnoreCase))
            return (false, "Transaction is not successful.", UserIdFromPaystackData(data));

        if (data.TryGetProperty("amount", out var amount) && amount.TryGetInt32(out var paidMinor) && paidMinor != priceMinor)
            return (false, "Paid amount does not match the configured price.", UserIdFromPaystackData(data));

        var user = UserIdFromPaystackData(data) ?? UserIdFromReference(reference);
        if (string.IsNullOrWhiteSpace(user))
            return (false, "Transaction has no user reference.", null);

        return (true, null, user);
    }
    catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
    {
        return (false, "Paystack verification error: " + ex.Message, null);
    }
}

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/api/brokers", () => brokerProfiles);

app.MapPost("/api/users", async (SignupRequest req) =>
{
    if (string.IsNullOrWhiteSpace(req.Name) || string.IsNullOrWhiteSpace(req.Email) || string.IsNullOrWhiteSpace(req.Fingerprint))
        return Results.BadRequest(new { error = "Name, email and fingerprint are required." });
    if (!brokerProfiles.Any(b => b.Key == req.BrokerKey))
        return Results.BadRequest(new { error = "Unknown broker." });

    var token = NewToken();
    var user = new UserRecord(
        Id: "USER-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(),
        Email: req.Email.Trim(),
        Name: req.Name.Trim(),
        BrokerKey: req.BrokerKey,
        Fingerprint: req.Fingerprint.Trim().ToLowerInvariant(),
        Token: token,
        TokenHash: HashToken(token),
        Paid: false,
        CreatedUtc: DateTimeOffset.UtcNow.ToString("o"),
        PaymentMethod: ""
    );

    await gate.WaitAsync();
    try
    {
        var users = LoadUsers();
        users.Add(user);
        SaveUsers(users);
    }
    finally { gate.Release(); }

    return Results.Ok(new { user.Id, user.Email, user.BrokerKey, user.CreatedUtc });
});

app.MapGet("/api/users/{id}/status", async (string id) =>
{
    await gate.WaitAsync();
    try
    {
        var user = LoadUsers().FirstOrDefault(u => u.Id == id);
        return user is null
            ? Results.NotFound(new { error = "User not found." })
            : Results.Ok(new { user.Id, user.Paid, user.BrokerKey, user.CreatedUtc, user.PaymentMethod });
    }
    finally { gate.Release(); }
});

app.MapGet("/api/users/{id}/package", async (string id) =>
{
    UserRecord? user;
    await gate.WaitAsync();
    try { user = LoadUsers().FirstOrDefault(u => u.Id == id); }
    finally { gate.Release(); }

    if (user is null) return Results.NotFound(new { error = "User not found." });
    var broker = brokerProfiles.FirstOrDefault(b => b.Key == user.BrokerKey);
    if (broker is null) return Results.Problem("Broker profile is missing from the catalog.");

    try
    {
        var bytes = await BuildPackageAsync(user, broker);
        return Results.File(bytes, "application/zip", $"TradeCopBot-{user.Id}.zip");
    }
    catch (Exception ex)
    {
        return Results.Problem(ex.Message);
    }
});

app.MapPost("/api/payment/checkout", async (PaymentRequest req) =>
{
    if (string.IsNullOrWhiteSpace(paystackSecretKey))
        return Results.Problem("Paystack is not configured. Set PAYSTACK_SECRET_KEY on the server.");

    UserRecord? user;
    await gate.WaitAsync();
    try { user = LoadUsers().FirstOrDefault(u => u.Id == req.UserId); }
    finally { gate.Release(); }

    if (user is null) return Results.NotFound(new { error = "User not found." });

    var method = (req.Method ?? "both").Trim().ToLowerInvariant();
    var channels = method switch
    {
        "mpesa" => new[] { "mobile_money" },
        "card" => new[] { "card" },
        _ => new[] { "mobile_money", "card" }
    };

    var reference = $"TCB-{user.Id}-{Guid.NewGuid():N}";
    var callbackUrl = publicBaseUrl.TrimEnd('/') + "/portal.html?paid=1&user="
        + Uri.EscapeDataString(user.Id) + "&reference=" + Uri.EscapeDataString(reference);

    var payload = new
    {
        email = user.Email,
        amount = priceMinor.ToString(),
        currency,
        reference,
        channels,
        callback_url = callbackUrl,
        metadata = new
        {
            userId = user.Id,
            plan = "paid",
            custom_fields = new[]
            {
                new { display_name = "User ID", variable_name = "user_id", value = user.Id }
            }
        }
    };

    try
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "transaction/initialize")
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + paystackSecretKey);

        using var response = await paystackHttp.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        if (!response.IsSuccessStatusCode || !root.TryGetProperty("status", out var apiStatus) || !apiStatus.GetBoolean())
        {
            var message = root.TryGetProperty("message", out var m) ? m.GetString() : "Paystack checkout failed.";
            return Results.Problem("Paystack checkout failed: " + message);
        }

        var data = root.GetProperty("data");
        var url = data.TryGetProperty("authorization_url", out var u) ? u.GetString() : null;
        if (string.IsNullOrWhiteSpace(url)) return Results.Problem("Paystack returned no checkout URL.");

        return Results.Ok(new
        {
            url,
            reference,
            accessCode = data.TryGetProperty("access_code", out var a) ? a.GetString() : null
        });
    }
    catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
    {
        return Results.Problem("Paystack checkout error: " + ex.Message);
    }
});

// Return/callback verification. Webhook remains the primary source of truth.
app.MapGet("/api/payment/verify", async (string userId, string reference) =>
{
    var verified = await VerifyPaystackTransactionAsync(reference);
    if (!verified.Ok)
        return Results.BadRequest(new { error = verified.Error ?? "Payment could not be verified." });
    if (!string.Equals(verified.UserId, userId, StringComparison.Ordinal))
        return Results.BadRequest(new { error = "Payment reference does not match this user." });

    await gate.WaitAsync();
    try
    {
        var users = LoadUsers();
        var idx = users.FindIndex(u => u.Id == userId);
        if (idx < 0) return Results.NotFound(new { error = "User not found." });
        users[idx] = users[idx] with { Paid = true, PaymentMethod = "paystack:" + reference };
        SaveUsers(users);
        return Results.Ok(new { ok = true, paid = true, userId });
    }
    finally { gate.Release(); }
});

app.MapPost("/api/payment/request", async (PaymentRequest req) =>
{
    await gate.WaitAsync();
    try
    {
        var users = LoadUsers();
        var idx = users.FindIndex(u => u.Id == req.UserId);
        if (idx < 0) return Results.NotFound(new { error = "User not found." });
        users[idx] = users[idx] with { PaymentMethod = "requested:" + req.Method };
        SaveUsers(users);
        return Results.Ok(new { ok = true, message = "Payment request recorded. Activation requires confirmed payment." });
    }
    finally { gate.Release(); }
});

app.MapPost("/api/owner/confirm-payment", async (HttpContext ctx, ConfirmRequest req) =>
{
    var expected = Environment.GetEnvironmentVariable("TRADECOP_OWNER_API_TOKEN");
    if (string.IsNullOrWhiteSpace(expected) || ctx.Request.Headers["X-Owner-Api-Token"].ToString() != expected)
        return Results.Unauthorized();

    await gate.WaitAsync();
    try
    {
        var users = LoadUsers();
        var idx = users.FindIndex(u => u.Id == req.UserId);
        if (idx < 0) return Results.NotFound(new { error = "User not found." });
        users[idx] = users[idx] with { Paid = true, PaymentMethod = "cash-confirmed" };
        SaveUsers(users);
        return Results.Ok(new { ok = true, paid = true });
    }
    finally { gate.Release(); }
});

app.MapPost("/api/payment/webhook", async (HttpContext ctx) =>
{
    if (string.IsNullOrWhiteSpace(paystackSecretKey) && string.IsNullOrWhiteSpace(paystackWebhookSecret))
        return Results.Problem("Paystack webhook is not configured.");

    using var ms = new MemoryStream();
    await ctx.Request.Body.CopyToAsync(ms);
    var raw = ms.ToArray();

    var newSignature = ctx.Request.Headers["Paystack-Signature"].ToString();
    var legacySignature = ctx.Request.Headers["X-Paystack-Signature"].ToString();
    if (!VerifyPaystackSignature(raw, newSignature, legacySignature, paystackWebhookSecret, paystackSecretKey))
        return Results.Unauthorized();

    JsonDocument doc;
    try { doc = JsonDocument.Parse(new ReadOnlyMemory<byte>(raw)); }
    catch (JsonException) { return Results.BadRequest(new { error = "Invalid webhook JSON." }); }

    using (doc)
    {
        var root = doc.RootElement;
        var eventName = root.TryGetProperty("event", out var e) ? e.GetString() : null;
        if (!string.Equals(eventName, "charge.success", StringComparison.Ordinal))
            return Results.Ok(new { received = eventName, paid = false });

        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            return Results.Ok(new { received = eventName, paid = false });

        var status = data.TryGetProperty("status", out var s) ? s.GetString() : null;
        if (!string.Equals(status, "success", StringComparison.OrdinalIgnoreCase))
            return Results.Ok(new { received = eventName, paid = false });

        var reference = data.TryGetProperty("reference", out var r) && r.ValueKind == JsonValueKind.String
            ? r.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(reference))
            return Results.Ok(new { received = eventName, paid = false });

        var verified = await VerifyPaystackTransactionAsync(reference);
        if (!verified.Ok)
            return Results.BadRequest(new { error = verified.Error ?? "Payment verification failed." });

        var userId = UserIdFromPaystackData(data) ?? verified.UserId;
        if (string.IsNullOrWhiteSpace(userId) || !string.Equals(userId, verified.UserId, StringComparison.Ordinal))
            return Results.BadRequest(new { error = "Webhook user does not match verified transaction." });

        await gate.WaitAsync();
        try
        {
            var users = LoadUsers();
            var idx = users.FindIndex(u => u.Id == userId);
            if (idx < 0) return Results.NotFound(new { error = "User not found." });
            users[idx] = users[idx] with { Paid = true, PaymentMethod = "paystack:" + reference };
            SaveUsers(users);
            return Results.Ok(new { ok = true, paid = true, userId });
        }
        finally { gate.Release(); }
    }
});

app.Run();

public record BrokerProfile(string Key, string Label, string Profile, string Symbol, string Symbols, string Note);

public record UserRecord(
    string Id,
    string Email,
    string Name,
    string BrokerKey,
    string Fingerprint,
    string Token,
    string TokenHash,
    bool Paid,
    string CreatedUtc,
    string PaymentMethod);

public record SignupRequest(string Name, string Email, string BrokerKey, string Fingerprint, string Plan);

public record PaymentRequest(string UserId, string Method);

public record ConfirmRequest(string UserId);
