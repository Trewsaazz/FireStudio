-- run: update items set qty = qty + 1 where id = 3
create trigger items_bu_off for items inactive before update position 5
as
begin
  new.qty = -1;
end
