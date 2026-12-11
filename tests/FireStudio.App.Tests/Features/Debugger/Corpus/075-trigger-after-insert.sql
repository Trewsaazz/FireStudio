-- run: insert into items (id, name) values (21, 'AfterIns')
create trigger items_ai for items active after insert position 0
as
begin
  insert into log (seq, msg) values (new.id, 'inserted ' || new.name);
end
