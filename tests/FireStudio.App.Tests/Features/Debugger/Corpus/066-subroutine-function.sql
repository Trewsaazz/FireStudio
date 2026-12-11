-- run: select * from with_sub_function(3)
create procedure with_sub_function (n integer) returns (r integer)
as
declare function triple (x integer) returns integer
as
begin
  return x * 3;
end
begin
  r = triple(n) + triple(1);
  suspend;
end
