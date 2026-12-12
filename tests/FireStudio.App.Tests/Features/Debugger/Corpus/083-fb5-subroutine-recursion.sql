-- engines: fb5
-- run: select * from sub_recursion(5)
create procedure sub_recursion (n integer) returns (r integer)
as
declare function fib (k integer) returns integer
as
begin
  if (k < 2) then return k;
  return fib(k - 1) + fib(k - 2);
end
begin
  r = fib(n);
  suspend;
end
