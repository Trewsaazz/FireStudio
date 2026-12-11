-- engines: fb5
-- run: select * from definer_proc
create procedure definer_proc returns (u varchar(31))
sql security definer
as
begin
  u = current_user;
  suspend;
end
