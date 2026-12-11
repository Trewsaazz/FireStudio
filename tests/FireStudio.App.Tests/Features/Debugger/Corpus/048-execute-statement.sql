-- run: execute procedure run_dynamic
create procedure run_dynamic
as
begin
  execute statement 'update items set qty = qty + 1 where id = 1';
end
