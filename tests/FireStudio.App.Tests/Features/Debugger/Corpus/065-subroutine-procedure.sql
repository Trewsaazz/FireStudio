-- run: select * from with_sub_procedure(3)
create procedure with_sub_procedure (n integer) returns (r integer)
as
declare procedure double_it (x integer) returns (y integer)
as
begin
  y = x * 2;
  suspend;
end
begin
  for select y from double_it(:n) into :r do
    suspend;
end
