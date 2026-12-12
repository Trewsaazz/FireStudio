-- run: select * from size_name(35)
create procedure size_name (n integer) returns (r varchar(10))
as
begin
  r = case when n < 10 then 'small' when n < 100 then 'medium' else 'large' end;
  suspend;
end
