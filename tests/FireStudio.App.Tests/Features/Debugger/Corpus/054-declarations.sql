-- run: select * from declarations
create procedure declarations returns (a integer, b varchar(20), c d_money, d type of column items.name, e integer)
as
declare variable v1 integer = 5;
declare variable v2 varchar(20) not null default 'x';
declare variable v3 d_money = 1.5;
declare variable v4 type of column items.price;
declare variable v5 type of d_money;
declare variable v6 numeric(18,4);
begin
  a = v1;
  b = v2;
  c = v3;
  d = 'name';
  e = null;
  v4 = 2.25;
  v5 = 3;
  v6 = v4 + v5;
  suspend;
end
