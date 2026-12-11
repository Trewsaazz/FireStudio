-- run: select 1 from rdb$database
create trigger on_connect_log active on connect position 0
as
declare variable v integer;
begin
  v = rdb$set_context('USER_SESSION', 'connected', 'yes');
end
