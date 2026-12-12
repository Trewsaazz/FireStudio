-- run: select * from call_exec_bare(5)
create procedure call_exec_bare (n integer) returns (r integer)
as
begin
  execute procedure helper_exec :n returning_values :r;
  suspend;
end
