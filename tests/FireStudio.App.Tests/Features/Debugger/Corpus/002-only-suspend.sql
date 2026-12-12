-- run: select * from only_suspend
create procedure only_suspend returns (x integer)
as
begin
  suspend;
end
