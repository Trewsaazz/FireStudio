-- run: select * from sub_with_locals
create procedure sub_with_locals returns (total integer)
as
declare function sum_to (n integer) returns integer
as
declare variable i integer = 0;
declare variable s integer = 0;
begin
  while (i < n) do
  begin
    i = i + 1;
    s = s + i;
  end
  return s;
end
begin
  total = sum_to(4);
  suspend;
end
