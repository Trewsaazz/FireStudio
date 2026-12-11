-- engines: fb5
-- run: select * from sibling_subs(3)
create procedure sibling_subs (n integer) returns (r integer)
as
declare function inc (x integer) returns integer
as
begin
  return x + 1;
end
declare function inc_twice (x integer) returns integer
as
begin
  return inc(inc(x));
end
begin
  r = inc_twice(n);
  suspend;
end
