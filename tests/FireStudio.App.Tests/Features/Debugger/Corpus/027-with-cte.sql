-- run: select * from category_totals
create procedure category_totals returns (category varchar(10), total numeric(18,2))
as
begin
  for with t as (select category, sum(price * qty) as s from items group by category)
      select category, s from t order by category into :category, :total do
    suspend;
end
