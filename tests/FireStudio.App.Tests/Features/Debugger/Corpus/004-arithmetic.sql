-- run: select * from arithmetic(7, 3)
create procedure arithmetic (a integer, b integer) returns (s integer, d integer, p bigint, q double precision)
as
begin
  s = a + b;
  d = a - b;
  p = cast(a as bigint) * b * 1000000;
  q = cast(a as double precision) / b;
  suspend;
end
