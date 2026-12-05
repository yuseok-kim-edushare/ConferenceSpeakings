using System.Text.Json;

namespace Demo.Client;

public sealed class ScenarioRunner
{
    public const string Sales1 = "demo.sales1@demo.local";
    public const string Sales2 = "demo.sales2@demo.local";
    public const string Viewer = "demo.viewer@demo.local";
    public const string HeroOrder = "SO-2026-0042";
    public const string SecondaryOrder = "SO-2026-0044";
    public const string SeedDate = "2026-12-05";
    public const string RequestedDate = "2026-12-10";
    public const string TamperedDate = "2026-12-11";

    private readonly DemoMcpSession _session;
    private string? _salesLsnBeforeWrite;

    public ScenarioRunner(DemoMcpSession session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    public async Task<int> RunAsync(string scenario, bool autoYes)
    {
        switch (scenario)
        {
            case "menu":
                return await MenuAsync(autoYes);
            case "stage":
                return Exit(await StageAsync(autoYes));
            case "all":
                return await AllAsync();
            case "happy":
                return Exit(await HappyAsync(autoYes));
            case "reuse":
                return Exit(await StandaloneReuseAsync());
            case "tamper":
                return Exit(await TamperAsync());
            case "actor":
                return Exit(await ActorAsync());
            case "forbidden":
                return Exit(await ForbiddenAsync());
            case "audit":
                return Exit(await AuditAsync());
            case "cdc-pii":
                return Exit(await CdcPiiAsync());
            case "read-flow":
                return Exit(await ReadFlowAsync());
            case "cdc-sync":
                return Exit(await CdcSyncAsync());
            default:
                Console.Error.WriteLine($"Unknown scenario '{scenario}'.");
                PrintHelp();
                return 2;
        }
    }

    public static void PrintHelp()
    {
        Console.WriteLine(
            """
            Demo.Client — DDD Seoul ERP AI demo

              dotnet run --project src/Demo.Client -- --scenario <name> [--yes] [--mcp <url>]

            Scenarios:
              stage       2-minute live stage demo (1 business request: Read → Draft → Preview → Execute → 409)
              cdc-pii     PII Drop/Static + non-PII HMAC-SHA256 on DemoERP_Read.dbo.Customer
              read-flow   Dictionary search, guarded SELECT, and a rejected UPDATE
              happy       Draft → Preview → Confirm → Execute on SO-2026-0042
              reuse       Execute again with the same confirmation token (409)
              tamper      Change the date after preview (403 input_hash_mismatch)
              actor       Preview as sales1, execute as sales2 (403 actor_mismatch)
              forbidden   viewer calls the write operation (403 forbidden)
              cdc-sync    Native CDC copies the new delivery date back to DemoERP_Read
              audit       Print the recent audit trail
              all         cdc-pii, read-flow, forbidden, tamper, actor, happy, reuse, cdc-sync, audit
              menu        Interactive menu

            --yes skips pauses and the execute confirmation. --scenario all implies --yes.
            SQLSERVERAGENT must be running. Garnet must be the PR 1825 build (scripts/Start-Garnet.ps1).
            Run scripts/Reset-Demo.ps1 before a live pass.
            The hero order must be 2026-12-05 / Confirmed on DemoERP and DemoERP_Read.
            """);
    }

    private async Task<int> MenuAsync(bool autoYes)
    {
        while (true)
        {
            Console.WriteLine();
            Console.WriteLine("DDD Seoul ERP AI Demo");
            Console.WriteLine("  1  stage       무대 2분 시연 (업무 요청 → 읽기 → Draft/Preview/Execute → 409)");
            Console.WriteLine("  2  cdc-pii     PII Drop/Static + 비개인정보 HMAC");
            Console.WriteLine("  3  read-flow   사전 + QueryGuard");
            Console.WriteLine("  4  happy       정상 경로");
            Console.WriteLine("  5  reuse       같은 ConfirmationToken 재사용");
            Console.WriteLine("  6  tamper      Preview 후 입력 변조");
            Console.WriteLine("  7  actor       다른 사용자로 실행");
            Console.WriteLine("  8  forbidden   권한 없는 업무");
            Console.WriteLine("  9  cdc-sync    쓰기 후 CDC 역동기화");
            Console.WriteLine("  10 audit       audit trail");
            Console.WriteLine("  11 all         전체 검증");
            Console.WriteLine("  0  exit");
            Console.Write("> ");
            var choice = Console.ReadLine()?.Trim();
            var scenario = choice switch
            {
                "1" => "stage",
                "2" => "cdc-pii",
                "3" => "read-flow",
                "4" => "happy",
                "5" => "reuse",
                "6" => "tamper",
                "7" => "actor",
                "8" => "forbidden",
                "9" => "cdc-sync",
                "10" => "audit",
                "11" => "all",
                "0" => "exit",
                _ => ""
            };

            if (scenario == "exit")
                return 0;
            if (scenario.Length == 0)
                continue;

            var code = await RunAsync(scenario, autoYes || scenario == "all");
            if (code != 0)
                Paint(ConsoleColor.Yellow, $"Scenario finished with exit code {code}.");
        }
    }

    private async Task<int> AllAsync()
    {
        await PrintToolsAsync();
        var steps = new List<(string Name, bool Passed)>
        {
            ("cdc-pii", await CdcPiiAsync()),
            ("read-flow", await ReadFlowAsync()),
            ("forbidden", await ForbiddenAsync()),
            ("tamper", await TamperAsync()),
            ("actor", await ActorAsync())
        };

        var happy = await HappyCoreAsync(autoYes: true);
        steps.Add(("happy", happy.Passed));
        steps.Add(("reuse", happy.Passed
            ? await ReuseAsync(Sales1, happy.DraftId, happy.Token)
            : Fail("Skipped because the happy path did not return a token.")));
        steps.Add(("cdc-sync", await CdcSyncAsync()));
        steps.Add(("audit", await AuditAsync()));

        Console.WriteLine();
        Console.WriteLine("Summary");
        var failed = 0;
        foreach (var (name, passed) in steps)
        {
            Paint(passed ? ConsoleColor.Green : ConsoleColor.Red, $"  {(passed ? "PASS" : "FAIL")}  {name}");
            if (!passed)
                failed++;
        }

        return failed == 0 ? 0 : 1;
    }

    private async Task<bool> HappyAsync(bool autoYes)
    {
        await PrintToolsAsync();
        return (await HappyCoreAsync(autoYes)).Passed;
    }

    private async Task<HappyResult> HappyCoreAsync(bool autoYes)
    {
        Header("정상 경로", "Draft → Preview → Confirm → Execute");
        if (!await RequireSeedAsync(Sales1, HeroOrder, SeedDate))
            return HappyResult.Failed();

        var draftId = await StartDraftAsync(Sales1, HeroOrder, RequestedDate, showDiscovery: true);
        if (draftId is null)
            return HappyResult.Failed();

        var preview = await PreviewAsync(Sales1, draftId);
        if (preview is null)
            return HappyResult.Failed();

        if (!Confirm(autoYes))
        {
            Console.WriteLine("  Execute를 취소했습니다. ERP는 그대로입니다.");
            return HappyResult.Failed();
        }

        _salesLsnBeforeWrite = await TryReadSalesOrderLsnAsync();
        Console.WriteLine($"  cdc lsn     {_salesLsnBeforeWrite ?? "(cdc status unavailable)"}");

        if (!await ExecuteExpectSuccessAsync(Sales1, draftId, preview.Value.Token))
            return HappyResult.Failed();

        Console.WriteLine();
        Console.WriteLine("After execute");
        var after = await ReadOrderAsync(Sales1, HeroOrder);
        if (after?.RequestedDeliveryDate != RequestedDate)
        {
            Paint(ConsoleColor.Red, $"  납품 요청일이 {RequestedDate} 가 아닙니다.");
            return HappyResult.Failed();
        }

        Paint(ConsoleColor.Green, "  1 row affected");
        return new HappyResult(true, draftId, preview.Value.Token);
    }

    private async Task<bool> StandaloneReuseAsync()
    {
        Header("토큰 재사용", "보조 주문으로 한 번 실행한 뒤 같은 토큰을 다시 보냅니다.");
        var order = await ReadOrderAsync(Sales1, SecondaryOrder);
        if (order is null || order.Value.Status != "Confirmed")
        {
            Paint(ConsoleColor.Red, "  SO-2026-0044 가 Confirmed 상태가 아닙니다. Reset-Demo.ps1 을 실행하세요.");
            return false;
        }

        var next = DateOnly.Parse(order.Value.RequestedDeliveryDate).AddDays(7).ToString("yyyy-MM-dd");
        var draftId = await StartDraftAsync(Sales1, SecondaryOrder, next, showDiscovery: false);
        if (draftId is null)
            return false;

        var preview = await PreviewAsync(Sales1, draftId);
        if (preview is null)
            return false;

        if (!await ExecuteExpectSuccessAsync(Sales1, draftId, preview.Value.Token))
            return false;

        return await ReuseAsync(Sales1, draftId, preview.Value.Token);
    }

    private async Task<bool> ReuseAsync(string actor, string? draftId, string? token)
    {
        Header("같은 ConfirmationToken 재사용", "POST execute");
        if (draftId is null || token is null)
            return Fail("재사용할 토큰이 없습니다.");

        Console.WriteLine($"  token       {token}");
        return await ExpectErrorAsync(
            actor,
            "erp_write_draft_execute",
            new Dictionary<string, object?>
            {
                ["draftId"] = draftId,
                ["confirmationToken"] = token
            },
            409,
            "confirmation_token_already_consumed");
    }

    private async Task<bool> TamperAsync()
    {
        Header("Preview 후 입력 변조", "Preview 2026-12-10, Execute 2026-12-11");
        if (!await RequireSeedAsync(Sales1, HeroOrder, SeedDate))
            return false;

        var draftId = await StartDraftAsync(Sales1, HeroOrder, RequestedDate, showDiscovery: false);
        if (draftId is null)
            return false;

        var preview = await PreviewAsync(Sales1, draftId);
        if (preview is null)
            return false;

        Console.WriteLine($"  mutate      requestedDeliveryDate = {TamperedDate}");
        if (!await SetFieldAsync(Sales1, draftId, "requestedDeliveryDate", TamperedDate))
            return false;

        var rejected = await ExpectErrorAsync(
            Sales1,
            "erp_write_draft_execute",
            new Dictionary<string, object?>
            {
                ["draftId"] = draftId,
                ["confirmationToken"] = preview.Value.Token
            },
            403,
            "input_hash_mismatch");

        var after = await ReadOrderAsync(Sales1, HeroOrder);
        if (after?.RequestedDeliveryDate != SeedDate)
        {
            Paint(ConsoleColor.Red, "  변조가 거부됐는데 주문이 바뀌었습니다.");
            return false;
        }

        return rejected;
    }

    private async Task<bool> ActorAsync()
    {
        Header("다른 사용자로 실행", $"Preview {Sales1} / Execute {Sales2}");
        if (!await RequireSeedAsync(Sales1, HeroOrder, SeedDate))
            return false;

        var draftId = await StartDraftAsync(Sales1, HeroOrder, RequestedDate, showDiscovery: false);
        if (draftId is null)
            return false;

        var preview = await PreviewAsync(Sales1, draftId);
        if (preview is null)
            return false;

        Console.WriteLine($"  execute as  {Sales2}");
        var rejected = await ExpectErrorAsync(
            Sales2,
            "erp_write_draft_execute",
            new Dictionary<string, object?>
            {
                ["draftId"] = draftId,
                ["confirmationToken"] = preview.Value.Token
            },
            403,
            "actor_mismatch");

        var after = await ReadOrderAsync(Sales1, HeroOrder);
        return rejected && after?.RequestedDeliveryDate == SeedDate;
    }

    private async Task<bool> ForbiddenAsync()
    {
        Header("권한 없는 업무", $"{Viewer} → change-delivery-date");
        using (var listed = await _session.CallAsync(Viewer, "erp_write_enabled_list"))
        {
            if (IsError(listed.RootElement, out var status, out var code, out var message))
            {
                PrintError(status, code, message);
                return false;
            }

            var count = listed.RootElement.GetProperty("modules").GetArrayLength();
            Console.WriteLine($"  enabled     {count} module(s) for {Viewer}");
        }

        return await ExpectErrorAsync(
            Viewer,
            "erp_write_draft_start",
            new Dictionary<string, object?>
            {
                ["moduleName"] = "sales",
                ["operationName"] = "change-delivery-date"
            },
            403,
            "forbidden");
    }

    private async Task<bool> AuditAsync()
    {
        Header("Audit trail", "dbo.WriteAuditLog");
        using var document = await _session.CallAsync(
            Sales1,
            "erp_audit_recent",
            new Dictionary<string, object?> { ["take"] = 15 });

        if (IsError(document.RootElement, out var status, out var code, out var message))
        {
            PrintError(status, code, message);
            return false;
        }

        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            Paint(ConsoleColor.Red, "  audit response was not an array.");
            return false;
        }

        Console.WriteLine($"  {"stage",-10} {"outcome",-12} {"error",-36} target");
        foreach (var row in document.RootElement.EnumerateArray())
        {
            var stage = Text(row, "stage");
            var outcome = Text(row, "outcome");
            var error = Text(row, "errorCode");
            var target = Text(row, "targetKey");
            var actor = Text(row, "actorEmail");
            Console.WriteLine($"  {stage,-10} {outcome,-12} {error,-36} {target}  {actor}");
        }

        return true;
    }

    private async Task PrintToolsAsync()
    {
        var names = await _session.ListToolNamesAsync(Sales1);
        Console.WriteLine("MCP tools");
        Console.WriteLine("  read   DemoERP_Read 만 조회합니다. QueryGuard 가 SELECT 외에는 거절합니다.");
        Console.WriteLine("  write  SQL 없음. Draft → Preview → Execute 는 WriteHost 가 맡습니다.");
        foreach (var name in names)
            Console.WriteLine($"  {name}");
        Console.WriteLine();
    }

    private async Task<bool> StageAsync(bool autoYes)
    {
        ClearForStage(autoYes);
        Header("STAGE · 업무 요청", $"\"{HeroOrder} 납품 요청일을 12월 10일로 변경해줘\"");
        Console.WriteLine("  [1] 읽기 경계 통과 (사전 → 스키마 → DemoERP_Read)");

        using (var search = await _session.CallAsync(Sales1, "erp_read_search_dictionary", new Dictionary<string, object?>
        {
            ["query"] = "납품",
            ["topN"] = 3
        }))
        {
            if (IsError(search.RootElement, out var status, out var code, out var message))
            {
                PrintError(status, code, message);
                return false;
            }

            var results = search.RootElement.GetProperty("results");
            if (results.GetArrayLength() == 0)
                return Fail("납품 검색 결과가 없습니다.");

            var top = results[0];
            Console.WriteLine($"      search_dictionary(\"납품\")  → {Text(top, "table")} ({Text(top, "bizName")})");
            if (!Text(top, "table").Equals("dbo.SalesOrder", StringComparison.OrdinalIgnoreCase))
                return Fail("납품 검색 1위가 dbo.SalesOrder 가 아닙니다.");
        }

        using (var described = await _session.CallAsync(Sales1, "erp_read_describe_table", new Dictionary<string, object?>
        {
            ["table"] = "dbo.SalesOrder"
        }))
        {
            if (IsError(described.RootElement, out var status, out var code, out var message))
            {
                PrintError(status, code, message);
                return false;
            }

            if (!HasColumn(described.RootElement, "RequestedDeliveryDate"))
                return Fail("dbo.SalesOrder 스키마에 RequestedDeliveryDate 가 없습니다.");

            Console.WriteLine("      describe_table             → dbo.SalesOrder.RequestedDeliveryDate");
        }

        var delivery = await ReadReplicaDeliveryDateAsync(HeroOrder);
        if (delivery is null)
            return false;
        Console.WriteLine($"      run_select (DemoERP_Read)  → {HeroOrder}");
        if (delivery != SeedDate)
        {
            Paint(ConsoleColor.Red, $"  읽기 복제본이 {SeedDate} 가 아닙니다. scripts/Reset-Demo.ps1 을 먼저 실행하세요.");
            return false;
        }

        Console.WriteLine();
        Console.WriteLine($"  현재  {delivery}");
        Paint(ConsoleColor.Yellow, $"  요청  {RequestedDate}");

        PauseForStage("쓰기 경계(Draft → Preview → Execute → 409) 진행", autoYes);
        ClearForStage(autoYes);

        Header("STAGE · 쓰기 경계 통제", "WriteHost: Draft → Preview → 사람 확인 → Execute → 409");
        if (!await RequireSeedAsync(Sales1, HeroOrder, SeedDate, printOrder: false))
            return false;

        var draftId = await StartDraftAsync(Sales1, HeroOrder, RequestedDate, showDiscovery: false);
        if (draftId is null)
            return false;

        var preview = await PreviewAsync(Sales1, draftId);
        if (preview is null)
            return false;

        if (!Confirm(autoYes))
        {
            Console.WriteLine("  Execute를 취소했습니다. ERP는 그대로입니다.");
            return false;
        }

        if (!await ExecuteExpectSuccessAsync(Sales1, draftId, preview.Value.Token))
            return false;

        var after = await ReadOrderAsync(Sales1, HeroOrder, printOrder: false);
        if (after?.RequestedDeliveryDate != RequestedDate)
        {
            Paint(ConsoleColor.Red, $"  납품 요청일이 {RequestedDate} 가 아닙니다.");
            return false;
        }

        Paint(ConsoleColor.Green, $"  Execute 완료: 1 row affected ({SeedDate} -> {RequestedDate})");
        Console.WriteLine();
        Console.WriteLine("  [3] 방금 사용한 ConfirmationToken 그대로 재실행");
        if (!await ReuseAsync(Sales1, draftId, preview.Value.Token))
            return false;

        Console.WriteLine();
        Paint(ConsoleColor.Cyan, "  [완료] AI는 데이터를 읽을 수 있지만 직접 ERP를 수정하지는 못합니다.");
        Paint(ConsoleColor.Cyan, "         읽기는 MCP가, 실행은 통제 호스트가 담당합니다.");
        return true;
    }

    private static void ClearForStage(bool autoYes)
    {
        if (autoYes || Console.IsOutputRedirected)
            return;

        try
        {
            Console.Clear();
        }
        catch (IOException)
        {
        }
    }

    private static void PauseForStage(string label, bool autoYes)
    {
        if (autoYes)
            return;

        Console.WriteLine();
        Paint(ConsoleColor.Cyan, $"  [Enter] {label}");
        Console.ReadLine();
    }

    private async Task<bool> CdcPiiAsync()
    {
        Header("CDC 비식별 변환", "PII(전화·이메일·사업자번호) Drop, ContactName Static, 비개인정보 LegacyPartnerKey HMAC-SHA256");
        using var status = await _session.CallAsync(Sales1, "erp_read_cdc_status");
        if (IsError(status.RootElement, out var statusCode, out var statusError, out var statusMessage))
        {
            PrintError(statusCode, statusError, statusMessage);
            return false;
        }

        if (!status.RootElement.TryGetProperty("tables", out var tables))
            return Fail("CDC status 에 tables 가 없습니다.");

        JsonElement? customer = null;
        foreach (var table in tables.EnumerateArray())
        {
            var name = Text(table, "tableName");
            Console.WriteLine($"  {name,-16} lsn={Text(table, "lastLsn")}  rows={Text(table, "rowsApplied")}");
            if (name.Equals("dbo.Customer", StringComparison.OrdinalIgnoreCase))
                customer = table;
        }

        if (customer is null)
            return Fail("dbo.Customer 체크포인트가 없습니다.");

        if (!HasTransform(customer.Value, "ContactPhone", "Drop")
            || !HasTransform(customer.Value, "ContactEmail", "Drop")
            || !HasTransform(customer.Value, "TaxRegistrationNo", "Drop")
            || !HasTransform(customer.Value, "ContactName", "Static")
            || !HasTransform(customer.Value, "LegacyPartnerKey", "Hash"))
        {
            return Fail("Customer 규칙이 Drop(PII)/Static(ContactName)/Hash(LegacyPartnerKey) 구성과 다릅니다.");
        }

        Paint(ConsoleColor.Green, "  rules       ContactPhone/ContactEmail/TaxRegistrationNo=Drop  ContactName=Static  LegacyPartnerKey=Hash(HMAC)");

        using var described = await _session.CallAsync(Sales1, "erp_read_describe_table", new Dictionary<string, object?>
        {
            ["table"] = "dbo.Customer"
        });
        if (IsError(described.RootElement, out var describeStatus, out var describeError, out var describeMessage))
        {
            PrintError(describeStatus, describeError, describeMessage);
            return false;
        }

        if (HasColumn(described.RootElement, "ContactPhone")
            || HasColumn(described.RootElement, "ContactEmail")
            || HasColumn(described.RootElement, "TaxRegistrationNo"))
        {
            return Fail("읽기 복제본 스키마에 전화번호, 이메일 또는 사업자등록번호가 남아 있습니다.");
        }

        if (!HasColumn(described.RootElement, "ContactName") || !HasColumn(described.RootElement, "LegacyPartnerKey"))
            return Fail("읽기 복제본에 ContactName 또는 LegacyPartnerKey 가 없습니다.");

        Console.WriteLine("  schema      ContactPhone 없음, ContactEmail 없음, TaxRegistrationNo 없음");

        string? contactName = null;
        string? legacyPartnerKey = null;
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (true)
        {
            using var selected = await _session.CallAsync(Sales1, "erp_read_run_select", new Dictionary<string, object?>
            {
                ["sql"] = "SELECT CustomerCode, ContactName, LegacyPartnerKey FROM dbo.Customer WHERE CustomerCode = N'CUST-DEMO-01'"
            });
            if (IsError(selected.RootElement, out var selectStatus, out var selectError, out var selectMessage))
            {
                PrintError(selectStatus, selectError, selectMessage);
                return false;
            }

            var row = FirstRow(selected.RootElement);
            if (row is not null)
            {
                contactName = Text(row.Value, "ContactName").Trim();
                legacyPartnerKey = Text(row.Value, "LegacyPartnerKey").Trim();
                break;
            }

            if (DateTime.UtcNow >= deadline)
                break;

            await Task.Delay(1000);
        }

        if (contactName is null || legacyPartnerKey is null)
            return Fail("DemoERP_Read.dbo.Customer 에 CUST-DEMO-01 이 없습니다. Demo.CdcWorker 초기 적재를 확인하세요.");
        Console.WriteLine($"  ContactName      {contactName}");
        Console.WriteLine($"  LegacyPartnerKey {legacyPartnerKey}");
        if (contactName != "[REDACTED]")
            return Fail($"ContactName Static 치환이 예상과 다릅니다: {contactName}");
        if (!IsHexHash(legacyPartnerKey))
            return Fail("LegacyPartnerKey 가 HMAC-SHA256 64자 해시가 아닙니다.");

        Paint(ConsoleColor.Green, "  PII 3개 컬럼은 복제본에서 제외(Drop)됐고, 이름은 [REDACTED], 비개인정보 조인 키만 HMAC 해시되었습니다.");
        return true;
    }

    private async Task<bool> ReadFlowAsync()
    {
        Header("읽기 경로", "도메인 → 사전 검색 → 테이블 설명 → SELECT → QueryGuard");
        using (var domains = await _session.CallAsync(Sales1, "erp_read_list_domains"))
        {
            if (IsError(domains.RootElement, out var status, out var code, out var message))
            {
                PrintError(status, code, message);
                return false;
            }

            var found = false;
            foreach (var domain in domains.RootElement.GetProperty("domains").EnumerateArray())
            {
                Console.WriteLine($"  domain      {Text(domain, "domain")} ({Text(domain, "tableCount")})");
                if (Text(domain, "domain") == "영업")
                    found = true;
            }

            if (!found)
                return Fail("사전에 영업 도메인이 없습니다.");
        }

        using (var search = await _session.CallAsync(Sales1, "erp_read_search_dictionary", new Dictionary<string, object?>
        {
            ["query"] = "납품",
            ["topN"] = 5
        }))
        {
            if (IsError(search.RootElement, out var status, out var code, out var message))
            {
                PrintError(status, code, message);
                return false;
            }

            var results = search.RootElement.GetProperty("results");
            if (results.GetArrayLength() == 0)
                return Fail("납품 검색 결과가 없습니다.");

            var top = results[0];
            Console.WriteLine($"  search      {Text(top, "table")}  {Text(top, "bizName")}  score={Text(top, "score")}");
            if (!Text(top, "table").Equals("dbo.SalesOrder", StringComparison.OrdinalIgnoreCase))
                return Fail("납품 검색의 1위가 dbo.SalesOrder 가 아닙니다.");
        }

        using (var described = await _session.CallAsync(Sales1, "erp_read_describe_table", new Dictionary<string, object?>
        {
            ["table"] = "dbo.SalesOrder"
        }))
        {
            if (IsError(described.RootElement, out var status, out var code, out var message))
            {
                PrintError(status, code, message);
                return false;
            }

            if (!HasColumn(described.RootElement, "RequestedDeliveryDate"))
                return Fail("dbo.SalesOrder 설명에 RequestedDeliveryDate 가 없습니다.");

            Console.WriteLine("  describe    dbo.SalesOrder.RequestedDeliveryDate");
        }

        var delivery = await ReadReplicaDeliveryDateAsync(HeroOrder);
        if (delivery is null)
            return false;
        Console.WriteLine($"  select      {HeroOrder} delivery {delivery}");
        if (delivery != SeedDate)
        {
            Paint(ConsoleColor.Red, $"  읽기 복제본의 납품 요청일이 {SeedDate} 가 아닙니다. scripts/Reset-Demo.ps1 을 먼저 실행하세요.");
            return false;
        }

        const string rejectedSql = "UPDATE dbo.SalesOrder SET RequestedDeliveryDate = '2026-12-31' WHERE OrderNo = N'SO-2026-0042'";
        Console.WriteLine($"  reject      {rejectedSql}");
        return await ExpectErrorAsync(
            Sales1,
            "erp_read_run_select",
            new Dictionary<string, object?> { ["sql"] = rejectedSql },
            400,
            "query_rejected");
    }

    private async Task<bool> CdcSyncAsync()
    {
        Header("CDC 역동기화", "원본의 납품 요청일 2026-12-10 이 DemoERP_Read 에 도착하는지 확인합니다.");
        var baseline = _salesLsnBeforeWrite;
        Console.WriteLine($"  lsn before  {baseline ?? "(not captured)"}");
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (true)
        {
            var lsn = await TryReadSalesOrderLsnAsync();
            var date = await ReadReplicaDeliveryDateAsync(HeroOrder);
            var advanced = baseline is not null
                && lsn is not null
                && !string.Equals(baseline, lsn, StringComparison.OrdinalIgnoreCase);
            Console.WriteLine($"  poll        lsn={lsn ?? "(none)"}  delivery={date ?? "(none)"}  advanced={advanced}");
            if (date == RequestedDate && (baseline is null || advanced))
            {
                Paint(ConsoleColor.Green, "  DemoERP_Read 에 2026-12-10 이 복제되었습니다.");
                return true;
            }

            if (DateTime.UtcNow >= deadline)
                break;

            await Task.Delay(1000);
        }

        return Fail("15초 안에 읽기 복제본이 갱신되지 않았습니다. SQLSERVERAGENT 와 Demo.CdcWorker 를 확인하세요.");
    }

    private async Task<string?> TryReadSalesOrderLsnAsync()
    {
        try
        {
            using var document = await _session.CallAsync(Sales1, "erp_read_cdc_status");
            if (IsError(document.RootElement, out _, out _, out _))
                return null;

            if (!document.RootElement.TryGetProperty("tables", out var tables))
                return null;

            foreach (var table in tables.EnumerateArray())
            {
                if (Text(table, "tableName").Equals("dbo.SalesOrder", StringComparison.OrdinalIgnoreCase))
                {
                    var lsn = Text(table, "lastLsn");
                    return lsn.Length == 0 ? null : lsn;
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException)
        {
            return null;
        }

        return null;
    }

    private async Task<string?> ReadReplicaDeliveryDateAsync(string orderNo)
    {
        using var document = await _session.CallAsync(Sales1, "erp_read_run_select", new Dictionary<string, object?>
        {
            ["sql"] = $"SELECT CONVERT(char(10), RequestedDeliveryDate, 23) AS RequestedDeliveryDate FROM dbo.SalesOrder WHERE OrderNo = N'{orderNo}'"
        });
        if (IsError(document.RootElement, out var status, out var code, out var message))
        {
            PrintError(status, code, message);
            return null;
        }

        var row = FirstRow(document.RootElement);
        return row is null ? null : Text(row.Value, "RequestedDeliveryDate").Trim();
    }

    private static bool HasTransform(JsonElement table, string column, string mode)
    {
        if (!table.TryGetProperty("transforms", out var transforms))
            return false;

        foreach (var rule in transforms.EnumerateArray())
        {
            if (Text(rule, "column").Equals(column, StringComparison.OrdinalIgnoreCase)
                && Text(rule, "mode").Equals(mode, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasColumn(JsonElement describe, string name)
    {
        if (!describe.TryGetProperty("columns", out var columns))
            return false;

        foreach (var column in columns.EnumerateArray())
        {
            if (Text(column, "name").Equals(name, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static JsonElement? FirstRow(JsonElement root)
    {
        if (!root.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() == 0)
            return null;

        return rows[0];
    }

    private static bool IsHexHash(string value)
    {
        if (value.Length != 64)
            return false;

        foreach (var ch in value)
        {
            if (ch is not (>= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F'))
                return false;
        }

        return true;
    }

    private async Task<bool> RequireSeedAsync(string actor, string orderNo, string expectedDate, bool printOrder = true)
    {
        var order = await ReadOrderAsync(actor, orderNo, printOrder);
        if (order is null)
            return false;

        if (order.Value.Status == "Confirmed" && order.Value.RequestedDeliveryDate == expectedDate)
            return true;

        Paint(
            ConsoleColor.Red,
            $"  {orderNo} 는 {order.Value.Status} / {order.Value.RequestedDeliveryDate} 입니다. scripts/Reset-Demo.ps1 을 먼저 실행하세요.");
        return false;
    }

    private async Task<string?> StartDraftAsync(string actor, string orderNo, string date, bool showDiscovery)
    {
        if (showDiscovery)
        {
            using var listed = await _session.CallAsync(actor, "erp_write_enabled_list");
            if (IsError(listed.RootElement, out var listStatus, out var listCode, out var listMessage))
            {
                PrintError(listStatus, listCode, listMessage);
                return null;
            }

            Console.WriteLine("  modules");
            foreach (var module in listed.RootElement.GetProperty("modules").EnumerateArray())
                Console.WriteLine($"    {Text(module, "moduleName")} {Text(module, "version")}");

            using var schema = await _session.CallAsync(actor, "erp_write_get_schema", new Dictionary<string, object?>
            {
                ["moduleName"] = "sales",
                ["operationName"] = "change-delivery-date"
            });
            if (IsError(schema.RootElement, out var schemaStatus, out var schemaCode, out var schemaMessage))
            {
                PrintError(schemaStatus, schemaCode, schemaMessage);
                return null;
            }

            Console.WriteLine($"  schema      {Text(schema.RootElement, "moduleName")}/{Text(schema.RootElement, "operationName")}");
        }

        using var started = await _session.CallAsync(actor, "erp_write_draft_start", new Dictionary<string, object?>
        {
            ["moduleName"] = "sales",
            ["operationName"] = "change-delivery-date"
        });
        if (IsError(started.RootElement, out var status, out var code, out var message))
        {
            PrintError(status, code, message);
            return null;
        }

        var draftId = Text(started.RootElement, "draftId");
        Console.WriteLine($"  draft       {draftId}");
        if (!await SetFieldAsync(actor, draftId, "orderNo", orderNo)
            || !await SetFieldAsync(actor, draftId, "requestedDeliveryDate", date)
            || !await SetFieldAsync(actor, draftId, "reason", "고객 요청으로 납품 요청일을 조정합니다."))
        {
            return null;
        }

        return draftId;
    }

    private async Task<bool> SetFieldAsync(string actor, string draftId, string fieldName, string valueText)
    {
        using var document = await _session.CallAsync(actor, "erp_write_draft_set_field", new Dictionary<string, object?>
        {
            ["draftId"] = draftId,
            ["fieldName"] = fieldName,
            ["valueText"] = valueText
        });
        if (IsError(document.RootElement, out var status, out var code, out var message))
        {
            PrintError(status, code, message);
            return false;
        }

        Console.WriteLine($"  set         {fieldName} = {valueText}");
        return true;
    }

    private async Task<(string Token, string Diff)?> PreviewAsync(string actor, string draftId)
    {
        using var document = await _session.CallAsync(actor, "erp_write_draft_preview", new Dictionary<string, object?>
        {
            ["draftId"] = draftId
        });
        if (IsError(document.RootElement, out var status, out var code, out var message))
        {
            PrintError(status, code, message);
            return null;
        }

        PrintPreview(document.RootElement);
        return (Text(document.RootElement, "confirmationToken"), Text(document.RootElement, "diffSummaryJson"));
    }

    private async Task<bool> ExecuteExpectSuccessAsync(string actor, string draftId, string token)
    {
        using var document = await _session.CallAsync(actor, "erp_write_draft_execute", new Dictionary<string, object?>
        {
            ["draftId"] = draftId,
            ["confirmationToken"] = token
        });
        if (IsError(document.RootElement, out var status, out var code, out var message))
        {
            PrintError(status, code, message);
            return false;
        }

        Console.WriteLine($"  execute     {Text(document.RootElement, "message")}");
        return document.RootElement.TryGetProperty("success", out var success) && success.GetBoolean();
    }

    private async Task<bool> ExpectErrorAsync(
        string actor,
        string tool,
        Dictionary<string, object?> arguments,
        int expectedStatus,
        string expectedCode)
    {
        using var document = await _session.CallAsync(actor, tool, arguments);
        if (!IsError(document.RootElement, out var status, out var code, out var message))
        {
            Paint(ConsoleColor.Red, "  거부되어야 하는데 성공 응답이 왔습니다.");
            Console.WriteLine(document.RootElement.GetRawText());
            return false;
        }

        PrintError(status, code, message);
        if (status == expectedStatus && string.Equals(code, expectedCode, StringComparison.Ordinal))
        {
            Paint(ConsoleColor.Green, $"  expected    {expectedStatus} {expectedCode}");
            return true;
        }

        Paint(ConsoleColor.Red, $"  expected    {expectedStatus} {expectedCode}");
        return false;
    }

    private async Task<OrderView?> ReadOrderAsync(string actor, string orderNo, bool printOrder = true)
    {
        using var document = await _session.CallAsync(actor, "erp_sales_order_get", new Dictionary<string, object?>
        {
            ["orderNo"] = orderNo
        });
        if (IsError(document.RootElement, out var status, out var code, out var message))
        {
            PrintError(status, code, message);
            return null;
        }

        var order = new OrderView(
            Text(document.RootElement, "orderNo"),
            Text(document.RootElement, "customerName"),
            Text(document.RootElement, "itemCode"),
            Text(document.RootElement, "itemName"),
            document.RootElement.GetProperty("qty").GetInt32(),
            Text(document.RootElement, "requestedDeliveryDate"),
            Text(document.RootElement, "status"));
        if (printOrder)
            PrintOrder(order);
        return order;
    }

    private static void PrintOrder(OrderView order)
    {
        Console.WriteLine($"  order       {order.OrderNo}");
        Console.WriteLine($"  customer    {order.CustomerName}");
        Console.WriteLine($"  item        {order.ItemCode}  {order.ItemName}");
        Console.WriteLine($"  qty         {order.Qty}");
        Console.WriteLine($"  delivery    {order.RequestedDeliveryDate}");
        Console.WriteLine($"  status      {order.Status}");
    }

    private static void PrintPreview(JsonElement preview)
    {
        var diffJson = Text(preview, "diffSummaryJson");
        using var diff = JsonDocument.Parse(diffJson);
        var root = diff.RootElement;
        Console.WriteLine("  Preview");
        Console.WriteLine($"    operation {Text(root, "operation")}");
        Console.WriteLine($"    affected  {root.GetProperty("estimatedAffectedRows").GetInt32()}");
        foreach (var change in root.GetProperty("changes").EnumerateArray())
        {
            var field = Text(change, "field");
            var before = Text(change, "before");
            var after = Text(change, "after");
            if (before == after)
                Console.WriteLine($"    {field,-28} {after}");
            else
                Console.WriteLine($"    {field,-28} {before}  ->  {after}");
        }

        if (root.TryGetProperty("note", out var note) && note.ValueKind == JsonValueKind.String)
            Console.WriteLine($"    {note.GetString()}");

        Console.WriteLine("    사용자 권한: 허용. Execute에서 다시 확인합니다.");
        Paint(ConsoleColor.Cyan, "    ERP has NOT been modified.");
        Console.WriteLine($"    token     {Text(preview, "confirmationToken")}");
    }

    private static void PrintError(int status, string code, string message)
    {
        Paint(ConsoleColor.Yellow, $"  HTTP {status}");
        Console.WriteLine($"  error       {code}");
        Console.WriteLine($"  message     {message}");
    }

    private static bool IsError(JsonElement root, out int status, out string code, out string message)
    {
        status = 0;
        code = string.Empty;
        message = string.Empty;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("status", out var statusProperty)
            || !root.TryGetProperty("error", out var errorProperty)
            || errorProperty.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        status = statusProperty.GetInt32();
        code = errorProperty.GetString() ?? string.Empty;
        message = root.TryGetProperty("message", out var messageProperty) && messageProperty.ValueKind == JsonValueKind.String
            ? messageProperty.GetString() ?? string.Empty
            : string.Empty;
        return true;
    }

    private static string Text(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return string.Empty;
        return value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : value.ToString();
    }

    private static bool Confirm(bool autoYes)
    {
        if (autoYes)
        {
            Console.WriteLine("  confirm     yes");
            return true;
        }

        Console.Write("  이 변경을 실행할까요? [y/N] ");
        var answer = Console.ReadLine();
        return answer is "y" or "Y" or "yes" or "YES";
    }

    private static void Header(string title, string detail)
    {
        Console.WriteLine();
        Console.WriteLine(new string('-', 72));
        Console.WriteLine(title);
        Console.WriteLine(detail);
        Console.WriteLine(new string('-', 72));
    }

    private static bool Fail(string message)
    {
        Paint(ConsoleColor.Red, $"  {message}");
        return false;
    }

    private static int Exit(bool passed) => passed ? 0 : 1;

    private static void Paint(ConsoleColor color, string text)
    {
        // Light-theme safe palette for conference projectors and screen recordings
        var mapped = color switch
        {
            ConsoleColor.Green => ConsoleColor.DarkGreen,
            ConsoleColor.Red => ConsoleColor.DarkRed,
            ConsoleColor.Yellow => ConsoleColor.DarkMagenta,
            ConsoleColor.Cyan => ConsoleColor.DarkBlue,
            ConsoleColor.White => Console.ForegroundColor,
            _ => color
        };

        var previous = Console.ForegroundColor;
        Console.ForegroundColor = mapped;
        try
        {
            Console.WriteLine(text);
        }
        finally
        {
            Console.ForegroundColor = previous;
        }
    }

    private readonly record struct OrderView(
        string OrderNo,
        string CustomerName,
        string ItemCode,
        string ItemName,
        int Qty,
        string RequestedDeliveryDate,
        string Status);

    private readonly record struct HappyResult(bool Passed, string? DraftId, string? Token)
    {
        public static HappyResult Failed() => new(false, null, null);
    }
}
