# DDD Seoul ERP AI Demo

발표 슬라이드의 **무대 2분 시연**과 **Q&A 시연 6개**를 로컬에서 그대로 밟아 보는 코드입니다. 청중이 채팅으로 ERP에 질문하는 앱은 아니고, `Demo.Client`가 그 순서를 재현합니다.

```text
Demo.Client
    │  MCP  (X-Demo-Actor)
    ▼
Demo.Mcp :5200
    ├─ ReadQueryMcpTools ── DemoERP_Read   사전 + QueryGuard. SELECT만.
    └─ SalesMcpTools ── HTTP JSON ── Demo.WriteHost :5100
                                      Draft → Preview → ConfirmationToken → Execute
                                      │
                                      ├─ Garnet :6379
                                      │    drafts · SET NX 잠금 · GETDEL 확인 토큰 · RequestId 원장
                                      ▼
                                 DemoERP  (원본, PII, native CDC)
                                      │  cdc.fn_cdc_get_all_changes_*
                                      ▼
                                 Demo.CdcWorker :5300
                                      │  Drop / Static / Hash (HMAC-SHA256)
                                      ▼
                                 DemoERP_Read
```

## 이 코드가 재현하는 범위

슬라이드만 보고 만들면 나오는 시연 슬라이스입니다. 발표에 있는 운영 시스템 전체는 아닙니다.

재현합니다.

- 업무 요청 한 건: `SO-2026-0042` 납품 요청일 `2026-12-05` → `2026-12-10`
- 읽기: 사전 검색(`납품`) → 스키마 → 복제본 `SELECT`
- 쓰기: `Draft` → `Preview` (`ERP has NOT been modified`) → 확인 → `Execute` (`1 row affected`) → 같은 토큰 재실행 `409`
- Q&A: Drop / Static / HMAC, `UPDATE` `400`, 입력 변조 `403`, 다른 사용자 `403`, 권한 없음 `403`, 쓰기 후 CDC 역동기화와 감사 로그
- 확인 토큰은 비교보다 먼저 소비합니다. Draft·토큰·RequestId 원장은 localhost Garnet에 있습니다.

재현하지 않습니다.

- OIDC, 행 수준 보안(RLS), AssemblyLoadContext 핫스왑
- 테이블 1,213개 사전, 파일 읽기 MCP, Mutual Signed-KEM
- HMAC 키 세대·DPAPI, 타입 투영, `expectedRevision` 일괄 입력
- 자유 발화 LLM. 순서는 시나리오 클라이언트가 고정합니다.

## 요구 사항

- .NET SDK 11 (데모)과 .NET SDK 10 (Garnet 서버는 `net10.0`)
- SQL Server Developer / Standard / Enterprise. 기본 인스턴스는 `localhost`
- SQL Server Agent (`SQLSERVERAGENT`). LocalDB와 Express는 native CDC를 쓸 수 없습니다
- `sqlcmd`
- **Garnet은 [microsoft/garnet#1825](https://github.com/microsoft/garnet/pull/1825) 브랜치를 사용합니다.** 해당 PR에서 종료 시 quiesce → 수신 중단 → 연결 drain → AOF 커밋을 명시적으로 수행하므로, 프로세스가 죽어도 Draft·확인 토큰·원장이 남습니다.

브랜치 정보는 `garnet/REQUIREMENT.json` 입니다. 커밋은 고정하지 않고, 시작할 때 그 브랜치 끝을 받아 빌드합니다.

| | |
| --- | --- |
| 저장소 | `https://github.com/yuseok-kim-edushare/garnet.git` |
| 브랜치 | `yuseok-kim/graceful_shutdown-v2` |

## 준비

Agent가 멈춰 있으면 관리자 PowerShell에서 먼저 시작합니다.

```powershell
Start-Service SQLSERVERAGENT
```

Garnet을 그 브랜치로 받아 띄웁니다. 기본 경로는 이 저장소 옆의 `C:\work\garnet` 입니다. 다른 경로면 `-GarnetRepo` 또는 `GARNET_REPO`를 줍니다.

```powershell
git clone --branch yuseok-kim/graceful_shutdown-v2 --single-branch https://github.com/yuseok-kim-edushare/garnet.git C:\work\garnet
.\scripts\Start-Garnet.ps1 -GarnetRepo C:\work\garnet
```

체크아웃이 없으면 `.\scripts\Start-Garnet.ps1 -Clone` 이 같은 브랜치를 받아 빌드합니다. 이미 있으면 브랜치 끝으로 맞춘 뒤 빌드합니다. 서버는 `127.0.0.1:6379`, AOF, `--shutdown-timeout 5`, `--data-finalization-timeout 15` 로 뜹니다. `6379`에 다른 프로세스가 있으면 스크립트는 거절합니다.

## 무대 2분 시연 (`--scenario stage`)

```powershell
.\scripts\Reset-Demo.ps1
.\scripts\Start-Demo.ps1
dotnet run --project src/Demo.Client -- --scenario stage
```

`Start-Demo.ps1`은 그 브랜치의 Garnet이 없으면 먼저 `Start-Garnet.ps1`을 호출합니다.

- **업무 요청**: `"SO-2026-0042 납품 요청일을 12월 10일로 변경해줘"`
- **1) 읽기 경계 통과**: `search_dictionary("납품")` → `describe_table` → `run_select` (`DemoERP_Read`) → 현재 `2026-12-05` / 요청 `2026-12-10`
- `[Enter]`로 호흡 조절
- **2) 쓰기 경계**: `Draft` → `Preview` (`2026-12-05 -> 2026-12-10`, `ERP has NOT been modified`) → `y` → `Execute` (`1 row affected`) → 같은 토큰 재실행 `409 confirmation_token_already_consumed`

전체 회귀(CDC PII, 읽기, 실패 케이스, 쓰기, CDC 역동기화, 감사):

```powershell
dotnet run --project src/Demo.Client -- --scenario all --yes
```

데모 프로세스만 내릴 때:

```powershell
.\scripts\Stop-Demo.ps1
```

Garnet은 일부러 남겨 둡니다. 쓰기 호스트를 다시 켜도 Draft와 원장은 AOF에 남아 있습니다. Garnet까지 내릴 때는 `Stop-Garnet.ps1`이 그 콘솔에 Ctrl+Break 한 번을 보냅니다. 새 콘솔 프로세스에서는 Ctrl+C가 꺼져 있고, Ctrl+Break가 이 브랜치의 정상 종료(quiesce → drain → AOF 커밋)로 들어갑니다. 신호를 한 번 더 보내면 AOF 커밋을 건너뜁니다.

```powershell
.\scripts\Stop-Garnet.ps1
.\scripts\Reset-Demo.ps1
```

## 시나리오와 슬라이드

| 시나리오 | 슬라이드에서 보여주는 것 |
| --- | --- |
| `stage` | 업무 요청 하나의 읽기·쓰기 경계 |
| `cdc-pii` | Drop · Static · HMAC-SHA256 |
| `read-flow` | 사전 검색과 `UPDATE` → `400 query_rejected` |
| `tamper` | Preview 후 입력 변조 → `403 input_hash_mismatch` |
| `actor` | 다른 사용자 실행 → `403 actor_mismatch` |
| `forbidden` | 권한 없는 업무 → `403 forbidden` |
| `cdc-sync` | 쓰기 후 native CDC가 복제본에 반영 |
| `audit` | 감사 로그 |

## CDC 비식별 규칙

`src/Demo.CdcWorker/Transforms/ColumnTransformPolicy.cs`:

| 컬럼 | 성격 | 변환 | 비고 |
| --- | --- | --- | --- |
| `ContactPhone` | 개인정보 | **Drop** | 복제본 스키마에서 제외 |
| `ContactEmail` | 개인정보 | **Drop** | 해시하지 않고 반출하지 않음 |
| `TaxRegistrationNo` | 개인정보 | **Drop** | 복제본 스키마에서 제외 |
| `ContactName` | 개인정보 | **Static** | `[REDACTED]` |
| `LegacyPartnerKey` | 비개인정보 조인 키 | **Hash (HMAC-SHA256)** | 키 `ddd-seoul-demo-hmac-key` |

기본 키(`CustomerCode`, `ItemCode`, `OrderNo`)는 Drop, Static, Hash 할 수 없습니다.

## 테스트

단위 테스트는 Garnet 없이 인메모리 세션 저장소를 씁니다. CDC·실행 통합 테스트는 SQL Server가 떠 있어야 합니다.

```powershell
.\scripts\Reset-Demo.ps1
dotnet test --project tests/Demo.Tests/Demo.Tests.csproj -c Debug
```

## 단계적 도입 순서

1. **1단계 · 읽기 경계**: PII를 `Drop`한 읽기 복제본 + `QueryGuard` 읽기 전용 연결
2. **2단계 · 의미 번역**: 핵심 테이블 20~30개부터 마크다운 사전 작성 + 읽기 MCP 연결
3. **3단계 · 쓰기 경계**: 빈도 높고 단순한 업무 1건에 `Draft → Preview → 1회용 토큰 → Execute`
4. **4단계 · 확장**: 팀·업무가 늘 때 RLS, ALC 무중단 모듈 교체, 서버 간 보안 채널을 순서대로 추가
