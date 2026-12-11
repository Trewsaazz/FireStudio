-- run: select * from named_handler(-3)
create procedure named_handler (n integer) returns (r varchar(20))
as
begin
  begin
    if (n < 0) then exception e_negative;
    r = 'fine';
    when exception e_negative do
      r = 'negative caught';
  end
  suspend;
end
