-- run: select 1 from rdb$database
create trigger ddl_audit active before any ddl statement position 0
as
begin
  if (rdb$get_context('DDL_TRIGGER', 'EVENT_TYPE') = 'DROP' and rdb$get_context('DDL_TRIGGER', 'OBJECT_NAME') = 'ITEMS') then
    exception e_negative;
end
