# dbo.Customer
도메인: 영업
업무명: 거래처
키워드: 거래처, customer, 고객, PII
민감도: internal

거래처 마스터. 읽기 복제본 DemoERP_Read 에만 조회한다.

CDC가 사내 프로세스를 떠나기 전에 개인정보를 거른 뒤의 모습이다.
- ContactPhone, ContactEmail, TaxRegistrationNo 는 Drop 되어 이 테이블에 없다.
- ContactName 은 원본 역추적이 불가능한 고정값 `[REDACTED]`(Static)으로 치환된다.
- LegacyPartnerKey 는 개인정보가 아닌 내부 조인 키이며, HMAC-SHA256(64자)으로 해시된다.

표준 조인: dbo.SalesOrder.CustomerCode = dbo.Customer.CustomerCode.
원본 DemoERP 의 전화번호, 이메일, 사업자등록번호는 이 사전과 읽기 MCP로 조회할 수 없다.
