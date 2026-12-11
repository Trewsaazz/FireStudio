-- run: select * from dynamic_count
create procedure dynamic_count returns (n integer)
as
begin
  execute statement 'select count(*) from items' into :n;
  suspend;
end
