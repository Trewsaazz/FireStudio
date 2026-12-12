-- run: update items set qty = qty + 1 where id = 2
create trigger items_bu_late for items active before update position 20
as
begin
  new.qty = new.qty + 1;
end
