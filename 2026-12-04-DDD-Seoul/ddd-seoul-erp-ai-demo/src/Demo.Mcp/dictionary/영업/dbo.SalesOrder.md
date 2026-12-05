# dbo.SalesOrder
도메인: 영업
업무명: 수주 납품
키워드: 수주, 납품, sales order, delivery, 납품요청일
민감도: internal

수주 헤더. 고객이 요청한 납품일은 RequestedDeliveryDate 이다.
상태는 Draft, Confirmed, Shipped, Cancelled 중 하나다.
시연 주문 SO-2026-0042 는 Confirmed 이고, 초기 납품 요청일은 2026-12-05 이다.
쓰기 경로는 이 테이블을 직접 고치지 않는다. change-delivery-date 는 WriteHost 의 Draft, Preview, ConfirmationToken, Execute 를 거친 뒤에만 원본 DemoERP 를 갱신한다.
갱신된 납품일은 SQL Server CDC 가 DemoERP_Read 로 다시 옮긴다.

표준 조인:
- dbo.Customer.CustomerCode = dbo.SalesOrder.CustomerCode
- dbo.Item.ItemCode = dbo.SalesOrder.ItemCode

수량 Qty 는 0보다 커야 한다. LastChangeReason, UpdatedBy, UpdatedRequestId, UpdatedAtUtc 는 쓰기 호스트가 실행에 성공했을 때 채워진다.
이 문장은 검색 결과의 짧은 스니펫 밖에 두기 위한 업무 설명이다. 납품 요청일을 바꾸는 업무는 영업 권한이 있는 사용자만 미리보기 토큰을 받은 뒤 한 번 실행할 수 있고, 같은 토큰으로 다시 실행하면 거절된다. 읽기 도구는 SELECT 만 허용하며 UPDATE 를 포함한 변경 구문은 QueryGuard 가 막는다.
