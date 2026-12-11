-- run: execute procedure notify
create procedure notify
as
begin
  post_event 'items_changed';
end
