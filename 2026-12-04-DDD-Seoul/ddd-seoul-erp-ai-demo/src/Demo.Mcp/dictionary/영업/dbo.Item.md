# dbo.Item
도메인: 영업
업무명: 품목
키워드: 품목, item, 자재
민감도: internal

품목 마스터. 단위는 Uom, 단가는 UnitPrice.
개인정보 컬럼은 없다.
표준 조인: dbo.SalesOrder.ItemCode = dbo.Item.ItemCode.
읽기 복제본은 RCSI 로 읽어 CDC 적재와 잠금이 부딪히지 않는다.
