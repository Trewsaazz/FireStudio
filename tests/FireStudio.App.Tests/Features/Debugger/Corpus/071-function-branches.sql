-- run: select clamp(150, 0, 100) from rdb$database
create function clamp (n integer, lo integer, hi integer) returns integer
as
begin
  if (n < lo) then return lo;
  if (n > hi) then return hi;
  return n;
end
