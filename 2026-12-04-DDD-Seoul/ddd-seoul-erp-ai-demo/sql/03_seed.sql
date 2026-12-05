/*
    Synthetic seed. No customer, employee, or order here exists outside this demo.
*/
USE DemoERP;
GO

INSERT INTO dbo.Customer
    (CustomerCode, CustomerName, Segment, CountryCode, LegacyPartnerKey, ContactName, ContactPhone, ContactEmail, TaxRegistrationNo)
VALUES
    (N'CUST-DEMO-01', N'Demo Manufacturing', N'Manufacturing', N'KR', N'LEGACY-ERP-P001', N'Kim Minsoo', N'010-0000-1042', N'minsoo.kim@demo-mfg.invalid', N'110-81-00042'),
    (N'CUST-DEMO-02', N'Northwind Robotics', N'Robotics', N'US', N'LEGACY-ERP-P002', N'Alex Rivera', N'010-0000-2088', N'alex.rivera@northwind-robotics.invalid', N'220-81-00088');
GO

INSERT INTO dbo.Item (ItemCode, ItemName, Uom, UnitPrice)
VALUES
    (N'PART-A1042', N'Precision Valve Assembly', N'EA', 18400.00),
    (N'PART-B2088', N'Servo Actuator Module', N'EA', 27650.00),
    (N'PART-C3100', N'Control Harness Kit', N'EA', 4320.00);
GO

INSERT INTO dbo.SalesOrder
    (OrderNo, CustomerCode, ItemCode, Qty, RequestedDeliveryDate, Status)
VALUES
    (N'SO-2026-0042', N'CUST-DEMO-01', N'PART-A1042', 120, '2026-12-05', N'Confirmed'),
    (N'SO-2026-0043', N'CUST-DEMO-02', N'PART-B2088',  40, '2026-12-12', N'Shipped'),
    (N'SO-2026-0044', N'CUST-DEMO-01', N'PART-C3100', 250, '2026-12-20', N'Confirmed');
GO
